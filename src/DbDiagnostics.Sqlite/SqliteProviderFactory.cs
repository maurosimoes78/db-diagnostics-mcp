using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Indexing;
using DbDiagnostics.Core.Plans;
using DbDiagnostics.Core.Providers;
using DbDiagnostics.Core.Safety;
using DbDiagnostics.Core.Schema;

namespace DbDiagnostics.Sqlite;

/// <summary>Concrete factory of the SQLite product family (Abstract Factory).</summary>
public sealed class SqliteProviderFactory : IDatabaseProviderFactory
{
    public string Name => "sqlite";

    public IReadOnlyCollection<string> Aliases { get; } = ["sqlite3"];

    public IReadOnlySession CreateSession(DatabaseOptions options, ExecutionLimits limits, IFunctionPolicy deniedFunctions) =>
        new SqliteReadOnlySession(options, limits, deniedFunctions);

    public ISchemaInspector CreateSchemaInspector(IReadOnlySession session) => new SqliteSchemaInspector(session);

    // The authorizer installed by the session already sees every function call while SQLite prepares it.
    public IStatementAuditor CreateStatementAuditor(IFunctionPolicy deniedFunctions) => NoStatementAudit.Instance;

    public IQueryExplainer CreateQueryExplainer(IReadOnlySession session, IStatementAuditor auditor) => new SqliteQueryExplainer(session);

    public IFullScanDetector CreateFullScanDetector() => new SqliteFullScanDetector();

    public ISqlDialect CreateDialect() => new AnsiSqlDialect(SqlSyntax.Sqlite);
}
