using DuckDB.EFCoreProvider.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Reflection;

namespace Gears.Data.DuckDb;

/// <summary>
/// The base for DuckDB data sources. Keys are stored as BLOBs, generated whole-number
/// external keys use sequences, and concurrency uses an application-incremented BIGINT token.
/// </summary>
/// <typeparam name="TData">The concrete DuckDB data source.</typeparam>
/// <typeparam name="TRecord">The record interface.</typeparam>
[DataSourceProvider(DataSourceProvider.DuckDb)]
public abstract class DuckDbDataSource<TData, TRecord>
    : EFCoreDataSource<TData, TRecord, Key>, IDataFileSource, IDatabaseSource, IDataSource
    where TData : DbContext, IDatabaseSource<TRecord, Key>
    where TRecord : IRecord
{
    private readonly DuckDbConnectionString _connectionString;

    /// <summary>Initializes a new DuckDB data source.</summary>
    protected DuckDbDataSource(DatabaseSettings settings, DbContextOptions options, ILogger logger)
        : base(settings, options, logger)
    {
        _connectionString = new DuckDbConnectionString(settings.ConnectionString);
        if (logger.IsEnabled(LogLevel.Trace))
            logger.LogTrace(
                "{DataSource} opened on {Path} (read-only: {ReadOnly}, in-memory: {Memory}).",
                GetType().Name,
                _connectionString.IsMemory ? ":memory:" : _connectionString.File.FullName,
                _connectionString.IsReadOnly,
                _connectionString.IsMemory);
    }

    IFileConnectionString IDataFileSource.ConnectionString => _connectionString;

    /// <summary>Configures <c>Id</c> as a generated 12-byte BLOB key.</summary>
    protected override EntityTypeBuilder ConfigureKey(EntityTypeBuilder builder)
    {
        builder.HasKey(nameof(IRecord.Id));
        builder.Property(nameof(IRecord.Id))
            .HasColumnType("BLOB")
            .HasConversion(new KeyByteConverter().ToValueConverter())
            .HasValueGenerator<KeyValueGenerator>()
            .ValueGeneratedOnAdd();
        return builder;
    }

    /// <summary>Uses DuckDB sequences for generated whole-number external keys.</summary>
    protected override EntityTypeBuilder ConfigureExternalKey(EntityTypeBuilder builder, Type recordType)
    {
        base.ConfigureExternalKey(builder, recordType);
        foreach (var property in ExternalKeys.Properties(recordType))
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (property.GetCustomAttribute<KeyAttribute>(true)?.Generated == KeyGeneration.Database
                && (type == typeof(short) || type == typeof(int) || type == typeof(long)
                    || type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong)))
                builder.Property(property.Name).UseAutoIncrement();
        }
        return builder;
    }

    /// <summary>Maps keys as BLOBs and the version token as BIGINT.</summary>
    protected override PropertyBuilder BuildProperty(EntityTypeBuilder builder, PropertyInfo property)
    {
        var propertyBuilder = base.BuildProperty(builder, property);
        if (property.PropertyType == typeof(Key))
            propertyBuilder.HasColumnType("BLOB")
                .HasConversion(new KeyByteConverter().ToValueConverter());
        if (property.VersionAttribute() is not null)
            propertyBuilder.HasColumnType("BIGINT")
                .HasConversion(new ValueConverter<object, long>(
                    value => Convert.ToInt64(value, CultureInfo.InvariantCulture),
                    value => value))
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        return propertyBuilder;
    }

    /// <inheritdoc/>
    protected override EntityTypeBuilder BuildIndexes(EntityTypeBuilder builder, Type type)
    {
        if (!IsValidType(type))
            return builder;

        var properties = type.GetProperties()
            .Where(property => property.GetCustomAttribute<DbIndexAttribute>() is not null)
            .ToList();
        foreach (var property in properties.Where(property => Index(property).GroupId < 0))
            BuildIndex(builder, new[] { property }.GroupBy(item => Index(item).GroupId).First());
        foreach (var group in properties.Where(property => Index(property).GroupId >= 0)
                     .GroupBy(property => Index(property).GroupId))
            BuildIndex(builder, group);
        return builder;
    }

    /// <inheritdoc/>
    protected override IndexBuilder BuildIndex(
        EntityTypeBuilder builder,
        IGrouping<long, PropertyInfo> group)
    {
        var attributes = group.Select(Index).ToList();
        var indexBuilder = builder.HasIndex(group.Select(property => property.Name).ToArray())
            .IsUnique(attributes.Any(attribute => attribute.Unique));
        var name = attributes.FirstOrDefault(attribute => !string.IsNullOrWhiteSpace(attribute.Name))?.Name;
        if (!string.IsNullOrWhiteSpace(name))
            indexBuilder.HasDatabaseName(name);
        if (attributes.Any(attribute => attribute.IsDecendng))
            indexBuilder.IsDescending();

        var filter = attributes.FirstOrDefault(attribute => !string.IsNullOrWhiteSpace(attribute.FilterSql));
        if (filter is not null)
            Logger.LogWarning(
                "{Entity}: ignored FilterSql on DbIndex {Index}; DuckDB has no filtered-index support.",
                builder.Metadata.Name,
                name ?? string.Join(",", group.Select(property => property.Name)));
        return indexBuilder;
    }

    /// <summary>
    /// Relationships don't cascade (<see cref="DeleteBehavior.Restrict"/>): DuckDB has no database
    /// cascade actions, and its foreign-key checks reject what EF would do on the client instead.
    /// A referenced row can't be deleted in the same transaction as the rows referencing it, and a
    /// row other rows reference can't have its own foreign key changed (so clearing dependents'
    /// keys fails too). Callers delete or repoint dependents first, in separate saves. The indexes
    /// EF adds by convention on foreign-key columns are removed (DuckDB rewrites an indexed column
    /// as a delete and insert, which a referenced row then fails); indexes declared with
    /// <see cref="DbIndexAttribute"/> are kept.
    /// </summary>
    protected override EntityTypeBuilder BuildRelationships(EntityTypeBuilder builder, Type recordType)
    {
        base.BuildRelationships(builder, recordType);
        foreach (var foreignKey in builder.Metadata.GetForeignKeys())
        {
            foreignKey.DeleteBehavior = DeleteBehavior.Restrict;
            foreach (var index in builder.Metadata.GetIndexes()
                         .Where(index => index.Properties.SequenceEqual(foreignKey.Properties))
                         .ToList())
            {
                if (((IConventionIndex)index).GetConfigurationSource() == ConfigurationSource.Convention)
                    builder.Metadata.RemoveIndex(index);
                else
                    Logger.LogDebug(
                        "{Entity}: kept the declared index {Index} on foreign key ({Columns}); updates of those columns are delete-and-insert in DuckDB.",
                        builder.Metadata.ClrType.Name,
                        index.GetDatabaseName(),
                        string.Join(", ", index.Properties.Select(p => p.Name)));
            }
        }
        return builder;
    }

    /// <summary>Gives owned collection rows an independently generated DuckDB sequence key.</summary>
    protected override EntityTypeBuilder BuildOwnsMany(
        EntityTypeBuilder builder,
        Type recordType,
        PropertyInfo property)
    {
        if (!property.PropertyType.IsEnumerableOrCollection())
            throw new ArgumentException("A property marked with DbOwnsMany must be a collection type.");

        var elementType = property.PropertyType.GetCollectionTypeVariable();
        builder.OwnsMany(elementType, property.Name, owned =>
        {
            var existingKey = elementType.GetProperty("Id");
            if (existingKey is null)
                owned.Property<long>("Id");
            else
                owned.Property(existingKey.PropertyType, existingKey.Name);
            owned.HasKey("Id");
            owned.Property("Id").UseAutoIncrement();
        });
        builder.Navigation(property.Name).AutoInclude();
        return builder;
    }

    /// <summary>
    /// Updates a record, writing only the columns whose values differ from the stored row.
    /// </summary>
    /// <remarks>
    /// A detached update marks every column modified. DuckDB executes an update of an indexed
    /// column as a delete and insert, so rewriting a referenced row's unchanged key or foreign key
    /// fails with <c>Violates foreign key constraint because key … is still referenced</c> (the
    /// shared <c>UpdateDetachedGraph_ModifiesAndAddsChildren</c> test, without this). The stored
    /// row is read once per record the call marks modified. Keys and concurrency tokens are left
    /// as the caller gave them, so a stale record still fails its concurrency check.
    /// </remarks>
    public override T Update<T>(T record) => Normalized(() => base.Update(record));

    /// <inheritdoc cref="Update{T}(T)"/>
    public override int Update<T>(IEnumerable<T> records) => Normalized(() => base.Update(records));

    /// <inheritdoc cref="Update{T}(T)"/>
    public override T Upsert<T>(T record) => Normalized(() => base.Upsert(record));

    /// <inheritdoc cref="Update{T}(T)"/>
    public override int Upsert<T>(IEnumerable<T> records) => Normalized(() => base.Upsert(records));

    /// <inheritdoc cref="Update{T}(T)"/>
    public override Task<T> UpdateAsync<T>(T record, CancellationToken token = default)
        => NormalizedAsync(() => base.Update(record), token);

    /// <inheritdoc cref="Update{T}(T)"/>
    public override Task<int> UpdateAsync<T>(IEnumerable<T> records, CancellationToken token = default)
        => NormalizedAsync(() => base.Update(records), token);

    /// <inheritdoc cref="Update{T}(T)"/>
    public override Task<T> UpsertAsync<T>(T record, CancellationToken token = default)
        => NormalizedAsync(() => base.Upsert(record), token);

    /// <inheritdoc cref="Update{T}(T)"/>
    public override Task<int> UpsertAsync<T>(IEnumerable<T> records, CancellationToken token = default)
        => NormalizedAsync(() => base.Upsert(records), token);

    /// <summary>Initializes and increments the BIGINT concurrency token.</summary>
    protected override void UpdateTimestamps()
    {
        base.UpdateTimestamps();
        foreach (var entry in ChangeTracker.Entries<IRecord>())
        {
            if (entry.Entity is ExternalRecord)
                continue;
            if (entry.State == EntityState.Added)
                entry.Entity.TimeStamp = 1L;
            else if (entry.State == EntityState.Modified)
                entry.Entity.TimeStamp =
                    Convert.ToInt64(entry.Entity.TimeStamp ?? 0L, CultureInfo.InvariantCulture) + 1;
        }
    }

    private static DbIndexAttribute Index(PropertyInfo property)
        => property.GetCustomAttribute<DbIndexAttribute>()
            ?? throw new InvalidOperationException("A DuckDB index property has no DbIndexAttribute.");

    /// <summary>Runs a write, then normalizes the entries it marked modified.</summary>
    private TResult Normalized<TResult>(Func<TResult> write)
    {
        var before = ModifiedEntities();
        var result = write();
        foreach (var entry in NewlyModified(before))
            Normalize(entry, entry.GetDatabaseValues());
        return result;
    }

    /// <inheritdoc cref="Normalized{TResult}(Func{TResult})"/>
    private async Task<TResult> NormalizedAsync<TResult>(Func<TResult> write, CancellationToken token)
    {
        var before = ModifiedEntities();
        var result = write();
        foreach (var entry in NewlyModified(before))
            Normalize(entry, await entry.GetDatabaseValuesAsync(token));
        return result;
    }

    private HashSet<object> ModifiedEntities()
        => ChangeTracker.Entries()
            .Where(entry => entry.State == EntityState.Modified)
            .Select(entry => entry.Entity)
            .ToHashSet(ReferenceEqualityComparer.Instance);

    /// <summary>The entries a write marked modified: only those, not ones modified earlier.</summary>
    private List<EntityEntry> NewlyModified(HashSet<object> before)
        => [.. ChangeTracker.Entries().Where(entry => entry.State == EntityState.Modified && !before.Contains(entry.Entity))];

    /// <summary>
    /// Takes the stored row as the original values, so only changed columns are written. Keys and
    /// concurrency tokens keep the caller's values: replacing a token's original value with the
    /// stored one would make every stale update pass its concurrency check.
    /// </summary>
    private static void Normalize(EntityEntry entry, PropertyValues? stored)
    {
        if (stored is null)
            return;
        foreach (var property in entry.Properties)
        {
            if (property.Metadata.IsPrimaryKey() || property.Metadata.IsConcurrencyToken)
                continue;
            var databaseValue = stored[property.Metadata.Name];
            property.OriginalValue = databaseValue;
            property.IsModified = !property.Metadata.GetValueComparer().Equals(databaseValue, property.CurrentValue);
        }
    }
}
