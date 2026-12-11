using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Plans;

namespace DbDiagnostics.Core.Redaction;

/// <summary>
/// Decorator: plan filters echo the literals of the query (e-mails, tokens...), so the
/// textual parts of a plan are passed through the redactor as well.
/// </summary>
public sealed class RedactingQueryExplainer : IQueryExplainer
{
    private readonly IQueryExplainer _inner;
    private readonly ITextRedactor _redactor;

    public RedactingQueryExplainer(IQueryExplainer inner, ITextRedactor redactor)
    {
        _inner = inner;
        _redactor = redactor;
    }

    public async Task<QueryPlan> ExplainAsync(string sql, bool analyze, CancellationToken cancellationToken)
    {
        var plan = await _inner.ExplainAsync(sql, analyze, cancellationToken).ConfigureAwait(false);
        return plan with
        {
            Sql = _redactor.Redact(plan.Sql),
            RawPlan = _redactor.Redact(plan.RawPlan),
            Root = Redact(plan.Root),
        };
    }

    private PlanNode Redact(PlanNode node) => node with
    {
        Operation = _redactor.Redact(node.Operation),
        Filter = node.Filter is null ? null : _redactor.Redact(node.Filter),
        Condition = node.Condition is null ? null : _redactor.Redact(node.Condition),
        Children = node.Children.Select(Redact).ToArray(),
    };
}
