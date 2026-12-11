using System.Globalization;
using DbDiagnostics.Core.Indexing;
using DbDiagnostics.Core.Plans;
using DbDiagnostics.Core.Schema;

namespace DbDiagnostics.PostgreSql;

/// <summary>A "Seq Scan" node carrying a Filter is a full scan that an index may avoid.</summary>
public sealed class PostgresFullScanDetector : IFullScanDetector
{
    private const string SequentialScan = "Seq Scan";
    private const string ParallelSequentialScan = "Parallel Seq Scan";

    public IEnumerable<FullScanFinding> Detect(QueryPlan plan) =>
        plan.Root.Descendants()
            .Where(n => n.Operation is SequentialScan or ParallelSequentialScan && n.Relation is not null && n.Filter is not null)
            .Select(n => new FullScanFinding(
                n.Relation!,
                n.Filter,
                RowsRead(n),
                Evidence(n),
                new[] { n.Relation!, TableName.Parse(n.Relation!).Name, n.Alias }.OfType<string>().ToArray()));

    // With ANALYZE, rows read = rows returned + rows removed by the filter, per loop.
    private static double? RowsRead(PlanNode node) =>
        node.ActualRows is { } actual
            ? (actual + (node.RowsRemovedByFilter ?? 0)) * (node.Loops ?? 1)
            : node.PlanRows;

    private static string Evidence(PlanNode node) =>
        node.RowsRemovedByFilter is { } removed
            ? string.Create(CultureInfo.InvariantCulture, $"{node.Operation} with Filter {node.Filter}, {removed:N0} rows removed by the filter")
            : $"{node.Operation} with Filter {node.Filter}";
}
