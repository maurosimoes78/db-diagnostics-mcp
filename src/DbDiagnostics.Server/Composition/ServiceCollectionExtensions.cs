using DbDiagnostics.Core.Logs;
using DbDiagnostics.Core.Providers;
using DbDiagnostics.Core.Redaction;
using DbDiagnostics.PostgreSql;
using DbDiagnostics.Server.Tools;
using DbDiagnostics.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DbDiagnostics.Server.Composition;

/// <summary>Composition root: the only place that knows the concrete types.</summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddDbDiagnostics(this IServiceCollection services, IConfiguration configuration)
    {
        var options = new DiagnosticsOptions();
        configuration.Bind(options);
        return services.AddDbDiagnostics(options);
    }

    public static IServiceCollection AddDbDiagnostics(this IServiceCollection services, DiagnosticsOptions options)
    {
        services.AddSingleton(options);
        services.AddSingleton(options.Logs);
        services.AddSingleton(TimeProvider.System);

        // Engines: register one more IDatabaseProviderFactory to support another database.
        services.AddSingleton<IDatabaseProviderFactory, SqliteProviderFactory>();
        services.AddSingleton<IDatabaseProviderFactory, PostgresProviderFactory>();
        services.AddSingleton<DatabaseProviderRegistry>();

        services.AddSingleton(_ => RedactionFactory.CreateTextRedactor(options.Redaction));
        services.AddSingleton(_ => RedactionFactory.CreateColumnPolicy(options.Redaction));
        services.AddSingleton<DatabaseToolkitProvider>();
        services.AddSingleton<ToolExecution>();

        services.AddSingleton<ILogLineParser, DefaultLogLineParser>();
        services.AddSingleton<LogFileCatalog>();
        services.AddSingleton<LogEntryReader>();
        services.AddSingleton<LogQueryService>();
        return services;
    }
}
