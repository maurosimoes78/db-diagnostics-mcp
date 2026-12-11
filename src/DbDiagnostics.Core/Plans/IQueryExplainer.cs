namespace DbDiagnostics.Core.Plans;

/// <summary>Produces an execution plan for a read-only query (Strategy per engine).</summary>
public interface IQueryExplainer
{
    /// <param name="sql">A single SELECT (or WITH ... SELECT) statement.</param>
    /// <param name="analyze">When true the query is actually executed to collect timings.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    Task<QueryPlan> ExplainAsync(string sql, bool analyze, CancellationToken cancellationToken);
}
