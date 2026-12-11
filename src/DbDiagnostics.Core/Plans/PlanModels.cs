namespace DbDiagnostics.Core.Plans;

/// <summary>One operator of an execution plan, normalised across engines.</summary>
public sealed record PlanNode(
    string Operation,
    string? Relation,
    string? Alias,
    string? IndexName,
    string? Filter,
    string? Condition,
    double? TotalCost,
    double? PlanRows,
    double? ActualTimeMs,
    double? ActualRows,
    double? Loops,
    double? RowsRemovedByFilter,
    IReadOnlyList<PlanNode> Children)
{
    public static PlanNode Simple(string operation, string? relation, IReadOnlyList<PlanNode> children) =>
        new(operation, relation, null, null, null, null, null, null, null, null, null, null, children);

    /// <summary>Depth-first enumeration of this node and all of its descendants.</summary>
    public IEnumerable<PlanNode> Descendants()
    {
        yield return this;
        foreach (var child in Children)
        {
            foreach (var node in child.Descendants())
            {
                yield return node;
            }
        }
    }
}

public sealed record QueryPlan(
    string Sql,
    bool Analyzed,
    PlanNode Root,
    string RawPlan,
    double? PlanningTimeMs,
    double? ExecutionTimeMs);
