using Microsoft.Extensions.DependencyInjection;
using Nexora.Core.Abstractions;
using Nexora.Data.Migrations;
using Nexora.Data.Repositories;
using Nexora.Data.Services;
using Nexora.Data.Sqlite;

namespace Nexora.Data.DependencyInjection;

/// <summary>
/// Registers Nexora SQLite persistence, repositories, and startup migrations in DI.
/// </summary>
public static class DataServiceCollectionExtensions
{
    public static IServiceCollection AddNexoraData(
        this IServiceCollection services,
        Action<NexoraDataOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        NexoraDataOptions options = new();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddSingleton<ISqliteConnectionFactory, SqliteConnectionFactory>();
        services.AddSingleton<DatabaseMigrationRunner>();
        services.AddHostedService<DatabaseMigrationHostedService>();

        services.AddSingleton<IDocumentRepository, DocumentRepository>();
        services.AddSingleton<ISessionRepository, SessionRepository>();
        services.AddSingleton<ISettingsRepository, SettingsRepository>();
        services.AddSingleton<ICacheRepository, CacheRepository>();
        services.AddSingleton<IDataMaintenanceService, DataMaintenanceService>();

        return services;
    }
}
