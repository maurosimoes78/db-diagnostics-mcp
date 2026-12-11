using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Plans;

namespace DbDiagnostics.Core.Safety;

/// <summary>Decorator: validates the SQL before the wrapped explainer ever sees it.</summary>
public sealed class GuardedQueryExplainer : IQueryExplainer
{
    private readonly IQueryExplainer _inner;
    private readonly SqlGuard _guard;

    public GuardedQueryExplainer(IQueryExplainer inner, SqlGuard guard)
    {
        _inner = inner;
        _guard = guard;
    }

    public Task<QueryPlan> ExplainAsync(string sql, bool analyze, CancellationToken cancellationToken) =>
        _inner.ExplainAsync(_guard.EnsureValid(sql), analyze, cancellationToken);
}
