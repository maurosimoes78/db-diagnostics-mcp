using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Indexing;
using DbDiagnostics.Core.Plans;
using DbDiagnostics.Core.Safety;
using DbDiagnostics.Core.Schema;

namespace DbDiagnostics.Core.Providers;

public sealed class DatabaseOptions
{
    /// <summary>Provider name, matched against <see cref="IDatabaseProviderFactory.Name"/> (e.g. "sqlite", "postgres").</summary>
    public string Provider { get; set; } = "sqlite";

    public string ConnectionString { get; set; } = string.Empty;
}

/// <summary>
/// Abstract Factory: creates the family of engine-specific objects that must be used together
/// (session, schema inspector, explainer, scan detector, dialect). Adding an engine means adding
/// one factory; nothing else in the server changes (Open/Closed).
/// </summary>
public interface IDatabaseProviderFactory
{
    string Name { get; }

    IReadOnlyCollection<string> Aliases { get; }

    IReadOnlySession CreateSession(DatabaseOptions options, ExecutionLimits limits, IFunctionPolicy deniedFunctions);

    ISchemaInspector CreateSchemaInspector(IReadOnlySession session);

    /// <summary>The engine-level check run before anything is executed.</summary>
    IStatementAuditor CreateStatementAuditor(IFunctionPolicy deniedFunctions);

    IQueryExplainer CreateQueryExplainer(IReadOnlySession session, IStatementAuditor auditor);

    IFullScanDetector CreateFullScanDetector();

    ISqlDialect CreateDialect();
}

/// <summary>Looks a provider factory up by name or alias (Registry).</summary>
public sealed class DatabaseProviderRegistry
{
    private readonly IReadOnlyList<IDatabaseProviderFactory> _factories;

    public DatabaseProviderRegistry(IEnumerable<IDatabaseProviderFactory> factories) => _factories = factories.ToArray();

    public IReadOnlyList<string> Names => _factories.Select(f => f.Name).ToArray();

    public IDatabaseProviderFactory Resolve(string name) =>
        _factories.FirstOrDefault(f =>
            string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)
            || f.Aliases.Contains(name, StringComparer.OrdinalIgnoreCase))
        ?? throw new DiagnosticsException(
            $"Unknown database provider '{name}'. Supported providers: {string.Join(", ", Names)}.");
}
