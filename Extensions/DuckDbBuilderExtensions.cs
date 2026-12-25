using DuckDB.EFCoreProvider.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Gears.Data.DuckDb;

/// <summary>Dependency-injection helpers for DuckDB data sources.</summary>
public static class DuckDbBuilderExtensions
{
    /// <summary>Registers a DuckDB data source using settings configured in code.</summary>
    public static IServiceCollection UseDuckDbDataSource<TInterface>(
        this IServiceCollection services,
        Action<DatabaseSettings> configureSettings,
        Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        where TInterface : class, IRecord
        => services.UseDuckDbDataSource(
            typeof(TInterface),
            DependenctInjectionExtentions.CreateSettings(configureSettings),
            configureProvider);

    /// <inheritdoc cref="UseDuckDbDataSource{TInterface}(IServiceCollection, Action{DatabaseSettings}, Action{DatabaseSettings, DbContextOptionsBuilder}?)"/>
    public static IServiceCollection UseDuckDbDataSource<TInterface>(
        this IServiceCollection services,
        Action<DatabaseSettings> configureSettings,
        Action<DbContextOptionsBuilder> configureOptions)
        where TInterface : class, IRecord
        => services.UseDuckDbDataSource<TInterface>(
            configureSettings,
            DependenctInjectionExtentions.Adapt(configureOptions));

    /// <summary>Registers a DuckDB data source for a runtime record interface.</summary>
    public static IServiceCollection UseDuckDbDataSource(
        this IServiceCollection services,
        Type interfaceType,
        Action<DatabaseSettings> configureSettings,
        Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        => services.UseDuckDbDataSource(
            interfaceType,
            DependenctInjectionExtentions.CreateSettings(configureSettings),
            configureProvider);

    /// <summary>Registers a DuckDB data source using existing settings.</summary>
    public static IServiceCollection UseDuckDbDataSource<TInterface>(
        this IServiceCollection services,
        DatabaseSettings settings,
        Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        where TInterface : class, IRecord
        => services.UseDuckDbDataSource(typeof(TInterface), settings, configureProvider);

    /// <inheritdoc cref="UseDuckDbDataSource{TInterface}(IServiceCollection, DatabaseSettings, Action{DatabaseSettings, DbContextOptionsBuilder}?)"/>
    public static IServiceCollection UseDuckDbDataSource<TInterface>(
        this IServiceCollection services,
        DatabaseSettings settings,
        Action<DbContextOptionsBuilder> configureOptions)
        where TInterface : class, IRecord
        => services.UseDuckDbDataSource(
            typeof(TInterface),
            settings,
            DependenctInjectionExtentions.Adapt(configureOptions));

    /// <summary>Registers a DuckDB data source for a runtime record interface.</summary>
    public static IServiceCollection UseDuckDbDataSource(
        this IServiceCollection services,
        Type interfaceType,
        DatabaseSettings settings,
        Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        => services.AddDataSource<DuckDbDataSourceOptions, DbContextOptionsBuilder>(
            interfaceType,
            DataSourceProvider.DuckDb,
            settings,
            ApplyDefaults,
            configureProvider);

    /// <summary>Registers a named DuckDB data source from configuration.</summary>
    public static IServiceCollection UseDuckDbDataSource<TInterface>(
        this IServiceCollection services,
        IConfiguration configuration,
        string name,
        Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        where TInterface : class, IRecord
        => services.UseDuckDbDataSource(
            typeof(TInterface),
            DependenctInjectionExtentions.ReadSettings(configuration, name),
            configureProvider);

    /// <inheritdoc cref="UseDuckDbDataSource{TInterface}(IServiceCollection, IConfiguration, string, Action{DatabaseSettings, DbContextOptionsBuilder}?)"/>
    public static IServiceCollection UseDuckDbDataSource<TInterface>(
        this IServiceCollection services,
        IConfiguration configuration,
        string name,
        Action<DbContextOptionsBuilder> configureOptions)
        where TInterface : class, IRecord
        => services.UseDuckDbDataSource<TInterface>(
            configuration,
            name,
            DependenctInjectionExtentions.Adapt(configureOptions));

    /// <summary>Registers a named DuckDB source for a runtime record interface.</summary>
    public static IServiceCollection UseDuckDbDataSource(
        this IServiceCollection services,
        Type interfaceType,
        IConfiguration configuration,
        string name,
        Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        => services.UseDuckDbDataSource(
            interfaceType,
            DependenctInjectionExtentions.ReadSettings(configuration, name),
            configureProvider);

    /// <summary>Applies the DuckDB connection, timeout, batch and migration settings.</summary>
    public static void ApplyDefaults(DatabaseSettings settings, DbContextOptionsBuilder options)
    {
        options.UseDuckDB(settings.ConnectionString, duck =>
        {
            duck.CommandTimeout(settings.ExecutionTimeout);
            duck.MaxBatchSize(settings.MaxBatchSize);
            if (!string.IsNullOrWhiteSpace(settings.Migrations.Assembly))
                duck.MigrationsAssembly(settings.Migrations.Assembly);
            duck.EnableBulkInsertBatching();
            duck.EnableBulkUpdateBatching();
            duck.EnableBulkDeleteBatching();
        });
    }
}
