using DuckDB.NET.Data;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace Gears.Data.DuckDb;

/// <summary>Creates DuckDB data sources.</summary>
/// <remarks>
/// A shared in-memory database (<c>Data Source=:memory:?cache=shared</c>) lives only while a
/// connection to it is open, and every Gears.Data call opens and closes its own. So the factory
/// keeps one "anchor" connection open per shared in-memory connection string, from the first data
/// source it opens on it until the factory is disposed with the service provider: the database
/// then lives as long as the application. A plain <c>:memory:</c> database is refused by settings
/// validation (each connection would get its own empty one).
/// </remarks>
public sealed class DuckDbDataSourceFactory : EFCoreDataSourceFactory, IDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<DuckDBConnection>> _anchors = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>Initializes a new DuckDB data source factory.</summary>
    public DuckDbDataSourceFactory(
        IServiceProvider services,
        DuckDbDataSourceOptions options,
        ILoggerFactory logFactory)
        : base(services, options, logFactory)
    {
    }

    /// <inheritdoc/>
    /// <remarks>Opens the anchor connection first when the data source is a shared in-memory database.</remarks>
    public override IDatabaseSource OpenDataSource(Type type)
    {
        Anchor(SettingsFor(type).ConnectionString);
        return base.OpenDataSource(type);
    }

    /// <summary>Opens (once) the connection that keeps a shared in-memory database alive.</summary>
    private void Anchor(string connectionString)
    {
        if (!new DuckDbConnectionString(connectionString).IsSharedMemory)
            return;
        ObjectDisposedException.ThrowIf(_disposed, this);
        _ = _anchors.GetOrAdd(connectionString, cs => new Lazy<DuckDBConnection>(() =>
        {
            var connection = new DuckDBConnection(cs);
            connection.Open();
            Logger.LogDebug("Opened the anchor connection of a shared in-memory DuckDB database.");
            return connection;
        })).Value;
    }

    /// <summary>Closes the anchor connections; their shared in-memory databases are discarded.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var anchor in _anchors.Values.Where(anchor => anchor.IsValueCreated))
            anchor.Value.Dispose();
        _anchors.Clear();
    }
}
