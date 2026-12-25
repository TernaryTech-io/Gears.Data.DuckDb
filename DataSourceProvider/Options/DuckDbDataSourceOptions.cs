using Microsoft.EntityFrameworkCore;

namespace Gears.Data.DuckDb;

/// <summary>DuckDB provider options: database settings and EF Core configuration.</summary>
public sealed class DuckDbDataSourceOptions : EntityFrameworkProviderOptions<DbContextOptionsBuilder>
{
}
