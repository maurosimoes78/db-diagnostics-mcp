using DbDiagnostics.Core;
using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Indexing;
using DbDiagnostics.Core.Plans;
using DbDiagnostics.Core.Providers;
using DbDiagnostics.Core.Redaction;
using DbDiagnostics.Core.Safety;
using DbDiagnostics.Core.Schema;

namespace DbDiagnostics.Server.Composition;

/// <summary>The database-facing services, already wrapped in their safety and redaction decorators.</summary>
public sealed record DatabaseToolkit(
    string Provider,
    ISchemaInspector Schema,
    IQueryExplainer Explainer,
    IQueryRunner Runner,
    IndexAdviceService IndexAdvice);

/// <summary>
/// Builds the <see cref="DatabaseToolkit"/> on first use (lazy initialisation), so the server starts —
/// and the log tools work — even when no database is configured; the database tools then report the
/// configuration problem instead of the process failing at start-up.
/// </summary>
public sealed class DatabaseToolkitProvider
{
    private readonly Lazy<DatabaseToolkit> _toolkit;

    public DatabaseToolkitProvider(
        DatabaseProviderRegistry registry,
        DiagnosticsOptions options,
        ITextRedactor redactor,
        ISensitiveColumnPolicy columnPolicy)
    {
        _toolkit = new Lazy<DatabaseToolkit>(
            () => Build(registry.Resolve(options.Database.Provider), options, redactor, columnPolicy),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public DatabaseToolkit Get() => _toolkit.Value;

    /// <summary>Wires one engine's product family together with the cross-cutting decorators.</summary>
    internal static DatabaseToolkit Build(
        IDatabaseProviderFactory factory,
        DiagnosticsOptions options,
        ITextRedactor redactor,
        ISensitiveColumnPolicy columnPolicy)
    {
        if (string.IsNullOrWhiteSpace(options.Database.ConnectionString))
        {
            throw new DiagnosticsException("No database is configured. Set Database:Provider and Database:ConnectionString.");
        }

        var dialect = factory.CreateDialect();
        var deniedFunctions = DeniedFunctionList.FromOptions(options.Safety);
        var guard = SqlGuard.CreateDefault(options.Safety, dialect.Syntax);
        var session = factory.CreateSession(options.Database, options.Limits, deniedFunctions);
        var auditor = factory.CreateStatementAuditor(deniedFunctions);
        var schema = factory.CreateSchemaInspector(session);

        // Decorators: the guard runs first, then the engine (which audits before executing), then redaction.
        var guardedExplainer = new GuardedQueryExplainer(factory.CreateQueryExplainer(session, auditor), guard);
        var explainer = new RedactingQueryExplainer(guardedExplainer, redactor);
        var runner = new GuardedQueryRunner(new RedactingQueryRunner(new QueryRunner(session, options.Limits, auditor), redactor, columnPolicy), guard);

        // The advisor reads the plan before redaction; the facade redacts its output.
        var advisor = new IndexAdvisor(factory.CreateFullScanDetector(), schema, dialect);
        return new DatabaseToolkit(factory.Name, schema, explainer, runner, new IndexAdviceService(guardedExplainer, advisor, redactor));
    }
}
