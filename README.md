# Gears.Data.DuckDb

Embedded DuckDB provider for Gears.Framework, built on the MIT-licensed
`DuckDB.EFCoreProvider` 1.35.0 and `Skuirrels.DuckDB.NET.Data.Full` 1.5.7.

## Configure

```csharp
public sealed class ProductDb : DuckDbDataSource<ProductDb, IProductRecord>
{
    public ProductDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
        : base(settings, options, logger)
    {
    }
}

public sealed class ProductProvider
    : DuckDbDataSourceProvider<ProductDb, IProductRecord>
{
    public ProductProvider(
        ILogger<ProductProvider> logger,
        DuckDbDataSourceFactory factory)
        : base(logger, factory)
    {
    }
}

services.UseDuckDbDataSource<IProductRecord>(settings =>
{
    settings.ConnectionString = "Data Source=products.duckdb";
});
```

The connection string is passed to DuckDB.NET unchanged. DuckDB.NET reads `Data Source` and
passes every other key to DuckDB as a configuration option.

- **A file** (`Data Source=products.duckdb`) is the normal choice. One process writes it at a time.
- **Shared in-memory** (`Data Source=:memory:?cache=shared`): one database for the whole
  application, discarded when it stops. DuckDB keeps it only while a connection is open, so
  `DuckDbDataSourceFactory` holds one open from the first call until the service provider is
  disposed. Useful for tests and temporary analytics.
- **Plain `:memory:`** fails settings validation: every connection gets its own empty database,
  and Gears.Framework opens one per call, so nothing would survive from one call to the next.
- **Read-only**: add `access_mode=READ_ONLY`. Writes then fail in DuckDB, and the builder refuses
  every operation that drops something.

## Mapping and behavior

- Ternary `Key` values are 12-byte `BLOB`s.
- `Version` is JSON text; `[DbVersion]` uses a BIGINT application-managed concurrency token.
- Whole-number external keys with `KeyGeneration.Database` use provider-managed DuckDB
  sequences and `RETURNING`.
- UUID, decimal, temporal, BLOB, LIST primitive collections, owned types and schemas are
  mapped through DuckDB.EFCoreProvider.
- The default schema is `main`; explicit `[DbTable]` schemas and
  `DatabaseSettings.Schema` are supported.
- `[DbIndex]` creates DuckDB indexes and unique indexes are enforced. Filtered indexes are
  logged and ignored; descending index flags have no storage-order effect in DuckDB's ART
  indexes. Updating indexed columns is a delete-and-insert operation in DuckDB.
- Relationships don't cascade. DuckDB has no `ON DELETE CASCADE`, and its foreign-key checks
  also refuse what EF would do instead: a referenced row can't be deleted in the same
  transaction as the rows referencing it, and a row other rows reference can't have its own
  foreign key changed. Delete or repoint dependents first, in a separate save.
- Updates and upserts read the stored row and write only the columns that changed (one extra
  `SELECT` per record). DuckDB executes an update of an indexed column as a delete and insert,
  which fails for a row other rows reference, so rewriting unchanged key columns would fail.
  The concurrency token keeps the caller's value: an update from a stale copy throws
  `DbUpdateConcurrencyException`.
- EF's automatic indexes on foreign-key columns are removed for the same reason (joins on them
  are unindexed); indexes you declare with `[DbIndex]`, unique ones included, are kept.
- `ExistingDatabase` protects destructive file/table drops. Builders create missing
  schemas/tables, scaffold and apply EF migrations, and delete a file plus its WAL.
- The provider enables DuckDB EF insert/update/delete batching options.

DuckDB is single-writer and analytical. Small per-row writes are slower than OLTP databases;
use it for embedded analytics and reporting, not a high-concurrency transaction server.

## File storage

The initial provider has no `IFileStore`. A chunked DuckDB file-store implementation remains
deferred until the 256 MB storage performance and catalog-fit measurements pass.

## Testing

```bash
dotnet test tests/Gears.Data.DuckDb.Tests --filter "Category!=Performance"
```

## Dependency notice

`DuckDB.EFCoreProvider`, Skuirrels DuckDB.NET, DuckDB native libraries, Apache Arrow and EF
Core retain their own licenses. See `THIRD-PARTY-NOTICES.md`.

## License

Gears.Data.DuckDb is MPL-2.0 licensed. Dependencies retain their own licenses.
