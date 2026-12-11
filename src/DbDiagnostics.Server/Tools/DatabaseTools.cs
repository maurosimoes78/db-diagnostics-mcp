using System.ComponentModel;
using DbDiagnostics.Core;
using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Indexing;
using DbDiagnostics.Core.Plans;
using DbDiagnostics.Core.Schema;
using DbDiagnostics.Server.Composition;
using ModelContextProtocol.Server;

namespace DbDiagnostics.Server.Tools;

/// <summary>Schema inspection, query plans, index advice and bounded read-only sampling.</summary>
[McpServerToolType]
public sealed class DatabaseTools
{
    private readonly DatabaseToolkitProvider _toolkit;
    private readonly ToolExecution _execution;

    public DatabaseTools(DatabaseToolkitProvider toolkit, ToolExecution execution)
    {
        _toolkit = toolkit;
        _execution = execution;
    }

    [McpServerTool(Name = "list_tables", Title = "List tables", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Lists the tables and views of the configured database, with their schema, kind and (when the engine knows it) an estimated row count.")]
    public Task<IReadOnlyList<TableSummary>> ListTablesAsync(CancellationToken cancellationToken) =>
        _execution.RunAsync(() => _toolkit.Get().Schema.ListTablesAsync(cancellationToken));

    [McpServerTool(Name = "describe_table", Title = "Describe table", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Describes one table: columns (type, nullability, default, primary key), indexes and foreign keys.")]
    public Task<TableInfo> DescribeTableAsync(
        [Description("Table name, optionally schema-qualified (e.g. \"orders\" or \"sales.orders\").")] string table,
        CancellationToken cancellationToken) =>
        _execution.RunAsync(async () =>
            await _toolkit.Get().Schema.DescribeTableAsync(table, cancellationToken).ConfigureAwait(false)
            ?? throw new DiagnosticsException($"Table '{table}' was not found. Use list_tables to see the available tables."));

    [McpServerTool(Name = "explain_query", Title = "Explain query", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Returns the execution plan of a single SELECT statement. With analyze=true the query is executed (inside a read-only transaction that is rolled back, under a timeout) to report real timings and row counts. Statements other than SELECT/WITH are rejected.")]
    public Task<QueryPlan> ExplainQueryAsync(
        [Description("A single SELECT (or WITH ... SELECT) statement.")] string sql,
        [Description("Execute the query to collect actual timings (EXPLAIN ANALYZE). Default false.")] bool analyze = false,
        CancellationToken cancellationToken = default) =>
        _execution.RunAsync(() => _toolkit.Get().Explainer.ExplainAsync(sql, analyze, cancellationToken));

    [McpServerTool(Name = "suggest_indexes", Title = "Suggest indexes", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Explains a SELECT statement, finds full table scans that filter rows and suggests indexes for them. The CREATE INDEX statements are returned as text and never executed.")]
    public Task<IndexAdvice> SuggestIndexesAsync(
        [Description("A single SELECT (or WITH ... SELECT) statement.")] string sql,
        [Description("Execute the query first so the advice can use actual row counts. Default false.")] bool analyze = false,
        CancellationToken cancellationToken = default) =>
        _execution.RunAsync(() => _toolkit.Get().IndexAdvice.AdviseAsync(sql, analyze, cancellationToken));

    [McpServerTool(Name = "run_select", Title = "Run read-only query", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Runs a single SELECT statement in a read-only transaction and returns at most maxRows rows (capped by the server limit). Sensitive columns and values (passwords, tokens, e-mails, card numbers...) are masked.")]
    public Task<QueryResult> RunSelectAsync(
        [Description("A single SELECT (or WITH ... SELECT) statement.")] string sql,
        [Description("Maximum number of rows to return; the server limit applies when omitted or larger.")] int? maxRows = null,
        CancellationToken cancellationToken = default) =>
        _execution.RunAsync(() => _toolkit.Get().Runner.RunAsync(sql, maxRows, cancellationToken));
}
