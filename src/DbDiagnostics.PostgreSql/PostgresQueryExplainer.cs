using System.Text.Json;
using DbDiagnostics.Core;
using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Plans;

namespace DbDiagnostics.PostgreSql;

/// <summary>
/// Runs <c>EXPLAIN (FORMAT JSON, VERBOSE)</c>, optionally with ANALYZE and BUFFERS, inside the read-only
/// session and maps the JSON plan onto <see cref="PlanNode"/>. VERBOSE makes every relation
/// schema-qualified, so advice never lands on a same-named table in another schema.
/// </summary>
public sealed class PostgresQueryExplainer : IQueryExplainer
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private readonly IReadOnlySession _session;
    private readonly IStatementAuditor _auditor;

    public PostgresQueryExplainer(IReadOnlySession session, IStatementAuditor auditor)
    {
        _session = session;
        _auditor = auditor;
    }

    public Task<QueryPlan> ExplainAsync(string sql, bool analyze, CancellationToken cancellationToken) =>
        _session.RunAsync(
            async (command, ct) =>
            {
                // EXPLAIN ANALYZE executes the statement, so the engine-level audit comes first.
                if (analyze)
                {
                    await _auditor.AuditAsync(command, sql, ct).ConfigureAwait(false);
                }

                command.Parameters.Clear();
                command.CommandText = (analyze ? "EXPLAIN (FORMAT JSON, VERBOSE, ANALYZE, BUFFERS) " : "EXPLAIN (FORMAT JSON, VERBOSE) ") + sql;
                var json = Convert.ToString(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture)
                    ?? throw new DiagnosticsException("PostgreSQL returned an empty plan.");
                return Parse(sql, analyze, json);
            },
            cancellationToken);

    internal static QueryPlan Parse(string sql, bool analyzed, string json)
    {
        using var document = JsonDocument.Parse(json);
        var top = document.RootElement[0];
        return new QueryPlan(
            sql,
            analyzed,
            ToNode(top.GetProperty("Plan")),
            JsonSerializer.Serialize(document.RootElement, Indented),
            Number(top, "Planning Time"),
            Number(top, "Execution Time"));
    }

    private static PlanNode ToNode(JsonElement plan)
    {
        var children = plan.TryGetProperty("Plans", out var plans)
            ? plans.EnumerateArray().Select(ToNode).ToArray()
            : [];

        var relation = Text(plan, "Relation Name");
        var schema = Text(plan, "Schema");
        return new PlanNode(
            Operation: Text(plan, "Node Type") ?? "Unknown",
            Relation: relation is not null && schema is not null ? $"{schema}.{relation}" : relation,
            Alias: Text(plan, "Alias"),
            IndexName: Text(plan, "Index Name"),
            Filter: Text(plan, "Filter") ?? Text(plan, "Join Filter"),
            Condition: Text(plan, "Index Cond") ?? Text(plan, "Hash Cond") ?? Text(plan, "Merge Cond") ?? Text(plan, "Recheck Cond"),
            TotalCost: Number(plan, "Total Cost"),
            PlanRows: Number(plan, "Plan Rows"),
            ActualTimeMs: Number(plan, "Actual Total Time"),
            ActualRows: Number(plan, "Actual Rows"),
            Loops: Number(plan, "Actual Loops"),
            RowsRemovedByFilter: Number(plan, "Rows Removed by Filter"),
            Children: children);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
}
