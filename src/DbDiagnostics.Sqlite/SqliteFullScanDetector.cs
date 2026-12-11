using DbDiagnostics.Core.Indexing;
using DbDiagnostics.Core.Plans;
using DbDiagnostics.Core.Safety;

namespace DbDiagnostics.Sqlite;

/// <summary>"SCAN &lt;table&gt;" without an index in an EXPLAIN QUERY PLAN is a full table scan.</summary>
public sealed class SqliteFullScanDetector : IFullScanDetector
{
    public IEnumerable<FullScanFinding> Detect(QueryPlan plan)
    {
        var scans = plan.Root.Descendants()
            .Select(node => (Node: node, Detail: SqlitePlanDetail.Parse(node.Operation)))
            .Where(x => x.Detail.IsFullTableScan)
            .ToArray();
        if (scans.Length == 0)
        {
            return [];
        }

        string predicate;
        IReadOnlyDictionary<string, string> aliases;
        try
        {
            predicate = SqlTextAnalysis.Predicates(plan.Sql);
            aliases = SqlTextAnalysis.TableAliases(plan.Sql);
        }
        catch (SqlSyntaxException)
        {
            return [];
        }

        return scans.Select(scan =>
        {
            var reference = scan.Detail.Alias ?? scan.Detail.Relation!;
            var table = aliases.TryGetValue(reference, out var resolved) ? resolved : scan.Detail.Relation!;
            var qualifiers = aliases.Where(a => string.Equals(a.Value, table, StringComparison.OrdinalIgnoreCase)).Select(a => a.Key).Append(table).ToArray();
            return new FullScanFinding(table, predicate, null, scan.Node.Operation, qualifiers);
        }).ToArray();
    }
}
