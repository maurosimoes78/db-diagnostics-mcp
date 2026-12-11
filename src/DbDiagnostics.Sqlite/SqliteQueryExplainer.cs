using System.Data.Common;
using System.Diagnostics;
using System.Text;
using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Plans;

namespace DbDiagnostics.Sqlite;

/// <summary>
/// Uses EXPLAIN QUERY PLAN. SQLite has no EXPLAIN ANALYZE, so "analyze" runs the query to the
/// end inside the read-only session and reports the elapsed time and the number of rows returned.
/// </summary>
public sealed class SqliteQueryExplainer : IQueryExplainer
{
    private const string RootOperation = "QUERY PLAN";
    private readonly IReadOnlySession _session;

    public SqliteQueryExplainer(IReadOnlySession session) => _session = session;

    public Task<QueryPlan> ExplainAsync(string sql, bool analyze, CancellationToken cancellationToken) =>
        _session.RunAsync(
            async (command, ct) =>
            {
                var steps = await ReadPlanAsync(command, sql, ct).ConfigureAwait(false);
                var root = PlanNode.Simple(RootOperation, null, BuildChildren(steps, parent: 0));
                var raw = Render(steps);
                if (!analyze)
                {
                    return new QueryPlan(sql, false, root, raw, null, null);
                }

                var (rows, elapsed) = await ExecuteAsync(command, sql, ct).ConfigureAwait(false);
                return new QueryPlan(sql, true, root with { ActualRows = rows, ActualTimeMs = elapsed }, raw, null, elapsed);
            },
            cancellationToken);

    private static async Task<IReadOnlyList<PlanStep>> ReadPlanAsync(DbCommand command, string sql, CancellationToken ct)
    {
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        var steps = new List<PlanStep>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            steps.Add(new PlanStep(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(3)));
        }

        return steps;
    }

    private static async Task<(double Rows, double ElapsedMs)> ExecuteAsync(DbCommand command, string sql, CancellationToken ct)
    {
        command.CommandText = sql;
        var stopwatch = Stopwatch.StartNew();
        long rows = 0;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows++;
            }
        }

        return (rows, stopwatch.Elapsed.TotalMilliseconds);
    }

    private static PlanNode[] BuildChildren(IReadOnlyList<PlanStep> steps, long parent) =>
        steps.Where(s => s.Parent == parent).Select(s => ToNode(s, BuildChildren(steps, s.Id))).ToArray();

    internal static PlanNode ToNode(PlanStep step, IReadOnlyList<PlanNode> children)
    {
        var detail = SqlitePlanDetail.Parse(step.Detail);
        return new PlanNode(step.Detail, detail.Relation, detail.Alias, detail.IndexName, null, null, null, null, null, null, null, null, children);
    }

    private static string Render(IReadOnlyList<PlanStep> steps)
    {
        var text = new StringBuilder(RootOperation).Append('\n');
        void Append(long parent, int depth)
        {
            foreach (var step in steps.Where(s => s.Parent == parent))
            {
                text.Append(' ', depth * 3).Append("|--").Append(step.Detail).Append('\n');
                Append(step.Id, depth + 1);
            }
        }

        Append(0, 0);
        return text.ToString().TrimEnd();
    }

    internal sealed record PlanStep(long Id, long Parent, string Detail);
}
