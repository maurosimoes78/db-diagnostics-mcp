using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Indexing;
using DbDiagnostics.Core.Plans;
using DbDiagnostics.Core.Providers;
using DbDiagnostics.Core.Safety;
using DbDiagnostics.Core.Schema;

namespace DbDiagnostics.PostgreSql;

/// <summary>Suggests CONCURRENTLY so that following the advice does not block writes on a live table.</summary>
public sealed class PostgresDialect : AnsiSqlDialect
{
    public PostgresDialect()
        : base(SqlSyntax.PostgreSql)
    {
    }

    protected override string CreateIndexKeyword => "CREATE INDEX CONCURRENTLY";
}

/// <summary>Concrete factory of the PostgreSQL product family (Abstract Factory).</summary>
public sealed class PostgresProviderFactory : IDatabaseProviderFactory
{
    public string Name => "postgres";

    public IReadOnlyCollection<string> Aliases { get; } = ["postgresql", "npgsql", "pg"];

    public IReadOnlySession CreateSession(DatabaseOptions options, ExecutionLimits limits, IFunctionPolicy deniedFunctions) =>
        new PostgresReadOnlySession(options, limits);

    public ISchemaInspector CreateSchemaInspector(IReadOnlySession session) => new PostgresSchemaInspector(session);

    public IStatementAuditor CreateStatementAuditor(IFunctionPolicy deniedFunctions) => new PostgresPlanAuditor(deniedFunctions);

    public IQueryExplainer CreateQueryExplainer(IReadOnlySession session, IStatementAuditor auditor) => new PostgresQueryExplainer(session, auditor);

    public IFullScanDetector CreateFullScanDetector() => new PostgresFullScanDetector();

    public ISqlDialect CreateDialect() => new PostgresDialect();
}
