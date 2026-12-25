using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace Gears.Data.DuckDb;

/// <summary>Creates, deletes and migrates a DuckDB file-backed store.</summary>
/// <typeparam name="TData">The DuckDB data source type.</typeparam>
[DataSourceProvider(DataSourceProvider.DuckDb)]
public sealed class DuckDbDataSourceBuilder<TData> : EFCoreDataSourceBuilder<TData>
    where TData : DbContext, IDatabaseSource
{
    private const int DeleteAttempts = 3;
    private static readonly TimeSpan DeleteDelay = TimeSpan.FromMilliseconds(100);
    private static readonly string[] CompanionSuffixes = [".wal", "-wal"];

    /// <summary>Initializes a new DuckDB data source builder.</summary>
    public DuckDbDataSourceBuilder(
        ILogger<DuckDbDataSourceBuilder<TData>> logger,
        DuckDbDataSourceFactory factory)
        : base(logger, factory)
    {
    }

    /// <summary>The full database file path, or <see langword="null"/> for in-memory stores.</summary>
    public string? DatabaseFilePath
    {
        get
        {
            var connection = new DuckDbConnectionString(Settings.ConnectionString);
            return connection.IsMemory ? null : Path.GetFullPath(connection.File.FullName);
        }
    }

    /// <summary>
    /// Whether the connection opens the database read-only (<c>access_mode=READ_ONLY</c>): the
    /// builder then refuses every operation that drops something.
    /// </summary>
    public bool IsReadOnlyConnection => new DuckDbConnectionString(Settings.ConnectionString).IsReadOnly;

    private BuildResult? RefuseIfReadOnly(string operation)
        => IsReadOnlyConnection
            ? Refuse($"Refusing to {operation}: {typeof(TData).Name}'s DuckDB connection is read-only (access_mode=READ_ONLY).")
            : null;

    /// <summary>Creates the database folder before using the shared EF builder.</summary>
    public override BuildResult CreateDatabase(bool dropIfExists)
    {
        if (dropIfExists && RefuseIfReadOnly("drop and recreate the database") is { } refused)
            return refused;
        try
        {
            if (DatabaseFilePath is { } path && Path.GetDirectoryName(path) is { Length: > 0 } folder)
                Directory.CreateDirectory(folder);
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Failed to create the DuckDB database folder for {typeof(TData).Name}.");
        }
        return base.CreateDatabase(dropIfExists);
    }

    /// <summary>Deletes the DuckDB file and WAL companions after checking protection settings.</summary>
    public override BuildResult DeleteDatabase()
    {
        if (!Settings.AllowsDestructiveChanges)
            return Refuse(DeleteRefusedMessage);
        if (RefuseIfReadOnly("delete the database") is { } refused)
            return refused;

        string? path;
        try
        {
            path = DatabaseFilePath;
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Failed to resolve the DuckDB database file for {typeof(TData).Name}.");
        }
        if (path is null)
            return BuildResult.NoChanges($"{typeof(TData).Name} is an in-memory DuckDB database; there is no file to delete.");

        var timer = Stopwatch.StartNew();
        var deleted = 0;
        foreach (var file in CompanionSuffixes.Select(suffix => path + suffix).Prepend(path))
        {
            if (!File.Exists(file))
                continue;
            var failure = TryDelete(file);
            if (failure is not null)
                return failure;
            deleted++;
        }

        if (deleted == 0)
            return BuildResult.NoChanges($"The DuckDB database {path} didn't exist; there was nothing to delete.");
        Logger.LogInformation(
            "Deleted DuckDB database {Path} ({Files} files) in {ElapsedMs:F1} ms.",
            path,
            deleted,
            timer.Elapsed.TotalMilliseconds);
        return BuildResult.Success($"Deleted the DuckDB database {path} ({deleted} files).");
    }

    /// <summary>Drops this data source's tables in dependent-first order without ALTER FOREIGN KEY.</summary>
    public override BuildResult DeleteTables()
    {
        if (Settings.Mode == DataSourceMode.ExistingDatabase)
            return Refuse($"Refusing to drop tables: {typeof(TData).Name} is configured as an existing database.");
        if (RefuseIfReadOnly("drop tables") is { } refused)
            return refused;

        try
        {
            using var db = OpenDataSource();
            var tables = db.Model.GetEntityTypes()
                .Where(entity => !entity.IsOwned() || entity.GetTableName() is not null)
                .Select(entity => (Name: entity.GetTableName(), Schema: entity.GetSchema()))
                .Where(table => table.Name is not null)
                .Distinct()
                .Select(table => (Name: table.Name!, table.Schema))
                .ToList();
            var dependencies = db.Model.GetEntityTypes()
                .SelectMany(entity => entity.GetForeignKeys())
                .Select(foreignKey => (
                    Dependent: (foreignKey.DeclaringEntityType.GetTableName()!,
                        foreignKey.DeclaringEntityType.GetSchema()),
                    Principal: (foreignKey.PrincipalEntityType.GetTableName()!,
                        foreignKey.PrincipalEntityType.GetSchema())))
                .Where(dependency => dependency.Dependent != dependency.Principal)
                .Distinct()
                .ToList();
            List<(string Name, string? Schema)> remaining = [.. tables];
            List<(string Name, string? Schema)> ordered = [];
            while (remaining.Count > 0)
            {
                var next = remaining.FirstOrDefault(table =>
                    !dependencies.Any(dependency =>
                        remaining.Contains(dependency.Dependent)
                        && dependency.Principal == table));
                if (next.Name is null)
                    throw new InvalidOperationException("The DuckDB model contains a foreign-key cycle that cannot be dropped.");
                remaining.Remove(next);
                ordered.Add(next);
            }

            var sql = db.GetService<Microsoft.EntityFrameworkCore.Storage.ISqlGenerationHelper>();
            foreach (var table in ordered)
                db.Database.ExecuteSqlRaw(
                    $"DROP TABLE IF EXISTS {sql.DelimitIdentifier(table.Name, table.Schema)}");
            Logger.LogInformation("Dropped {Count} tables of {DataSource}.", ordered.Count, typeof(TData).Name);
            return ordered.Count == 0
                ? BuildResult.NoChanges($"None of the tables of {typeof(TData).Name} existed.")
                : BuildResult.Success($"Dropped {ordered.Count} tables of {typeof(TData).Name}.");
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Failed to drop the tables of {typeof(TData).Name}.");
        }
    }

    /// <summary>Drops this data source's tables and now-empty schemas; refused on a read-only connection.</summary>
    public override BuildResult DeleteSchema()
        => RefuseIfReadOnly("drop the schema") ?? base.DeleteSchema();

    private BuildResult? TryDelete(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Delete(path);
                return null;
            }
            catch (IOException ex) when (attempt < DeleteAttempts)
            {
                Logger.LogWarning(
                    "Deleting DuckDB file {Path} failed (attempt {Attempt} of {Attempts}): {Message}. Retrying.",
                    path,
                    attempt,
                    DeleteAttempts,
                    ex.Message);
                Thread.Sleep(DeleteDelay * attempt);
            }
            catch (Exception ex)
            {
                return Fail(ex, $"Failed to delete DuckDB file {path}. Is another process using it?");
            }
        }
    }
}
