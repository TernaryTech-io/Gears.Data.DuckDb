namespace Gears.Data.DuckDb;

/// <summary>A DuckDB connection string identifying a file or in-memory database.</summary>
/// <remarks>
/// DuckDB.NET reads <c>Data Source</c> (or <c>DataSource</c>) and passes every other key to
/// DuckDB as a configuration option, so read-only access is DuckDB's <c>access_mode=READ_ONLY</c>.
/// </remarks>
public sealed class DuckDbConnectionString : FileConnectionString
{
    /// <summary>The in-memory database private to each connection.</summary>
    public const string Memory = ":memory:";

    /// <summary>
    /// The in-memory database every connection in the process shares while at least one is open.
    /// </summary>
    public const string SharedMemory = ":memory:?cache=shared";

    private string _path = "";

    /// <summary>Initializes a DuckDB file connection-string parser.</summary>
    /// <param name="connectionString">The DuckDB connection string.</param>
    public DuckDbConnectionString(string connectionString)
        : base(connectionString)
    {
    }

    /// <summary>The <c>Data Source</c>: a file path, <see cref="Memory"/> or <see cref="SharedMemory"/>.</summary>
    public string DataSource => _path;

    /// <summary>Whether the data source is in memory (private or shared).</summary>
    public bool IsMemory => string.IsNullOrWhiteSpace(_path)
        || _path.StartsWith(Memory, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the data source is the shared in-memory database (<see cref="SharedMemory"/>),
    /// which keeps its data while any connection to it stays open.
    /// </summary>
    public bool IsSharedMemory => _path.Equals(SharedMemory, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the data source is a plain <see cref="Memory"/> database, private to each connection:
    /// with a new connection per Gears.Data call it can't keep data between calls.
    /// </summary>
    public bool IsPrivateMemory => IsMemory && !IsSharedMemory;

    /// <inheritdoc/>
    public override FileInfo File => new(IsMemory ? Memory : _path);

    /// <summary>Whether the connection opens the database read-only (<c>access_mode=READ_ONLY</c>).</summary>
    public override bool IsReadOnly
        => ValuePairs.TryGetValue("access_mode", out var mode)
            && mode.Trim().Equals("READ_ONLY", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc/>
    protected override void ParseConnenctionString()
    {
        base.ParseConnenctionString();
        if (!ValuePairs.TryGetValue("Data Source", out var path) && !ValuePairs.TryGetValue("DataSource", out path))
            throw new ArgumentException("No 'Data Source' element is present in the DuckDB connection string.");
        _path = path.Trim();
    }
}
