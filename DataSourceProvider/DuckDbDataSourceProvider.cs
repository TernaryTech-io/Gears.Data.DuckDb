using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Gears.Data.DuckDb;

/// <summary>The base data source provider for DuckDB data sources.</summary>
/// <typeparam name="TData">The concrete DuckDB data source.</typeparam>
/// <typeparam name="TRecord">The record interface.</typeparam>
[DataSourceProvider(DataSourceProvider.DuckDb)]
public abstract class DuckDbDataSourceProvider<TData, TRecord>
    : DataSourceProvider<TData, TRecord, Key>
    where TData : DbContext, IDatabaseSource<TRecord, Key>
    where TRecord : IRecord
{
    /// <summary>Initializes a new DuckDB provider.</summary>
    protected DuckDbDataSourceProvider(ILogger logger, DuckDbDataSourceFactory factory)
        : base(logger, factory)
    {
    }

    /// <summary>DuckDB v1 has no Gears.Data file store.</summary>
    public override IFileStore OpenFileStore()
        => throw new NotSupportedException("DuckDB does not provide an IFileStore in Gears.Data.DuckDb v1.");
}
