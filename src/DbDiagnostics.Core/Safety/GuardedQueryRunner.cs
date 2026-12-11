using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Plans;

namespace DbDiagnostics.Core.Safety;

/// <summary>Decorator: validates the SQL before the wrapped runner ever sees it.</summary>
public sealed class GuardedQueryRunner : IQueryRunner
{
    private readonly IQueryRunner _inner;
    private readonly SqlGuard _guard;

    public GuardedQueryRunner(IQueryRunner inner, SqlGuard guard)
    {
        _inner = inner;
        _guard = guard;
    }

    public Task<QueryResult> RunAsync(string sql, int? maxRows, CancellationToken cancellationToken) =>
        _inner.RunAsync(_guard.EnsureValid(sql), maxRows, cancellationToken);
}
