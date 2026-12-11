using DbDiagnostics.Core.Plans;
using DbDiagnostics.Core.Redaction;

namespace DbDiagnostics.Core.Indexing;

public sealed record IndexAdvice(IReadOnlyList<IndexSuggestion> Suggestions, string Plan, string? Note);

/// <summary>
/// Facade for the suggest-indexes use case: explains the query, lets the advisor read the plan as
/// the engine produced it, and redacts only what goes back to the client — masking literals before
/// the advisor runs would change the predicates it analyses.
/// </summary>
public sealed class IndexAdviceService
{
    private const string NothingFound = "No filtered full table scan was found that an index would obviously help.";

    private readonly IQueryExplainer _explainer;
    private readonly IIndexAdvisor _advisor;
    private readonly ITextRedactor _redactor;

    /// <param name="explainer">A validated (guarded) explainer whose output is not redacted.</param>
    /// <param name="advisor">The advisor for the same engine.</param>
    /// <param name="redactor">Applied to the plan text and the suggestion reasons.</param>
    public IndexAdviceService(IQueryExplainer explainer, IIndexAdvisor advisor, ITextRedactor redactor)
    {
        _explainer = explainer;
        _advisor = advisor;
        _redactor = redactor;
    }

    public async Task<IndexAdvice> AdviseAsync(string sql, bool analyze, CancellationToken cancellationToken)
    {
        var plan = await _explainer.ExplainAsync(sql, analyze, cancellationToken).ConfigureAwait(false);
        var suggestions = await _advisor.SuggestAsync(plan, cancellationToken).ConfigureAwait(false);
        return new IndexAdvice(
            suggestions.Select(s => s with { Reason = _redactor.Redact(s.Reason) }).ToArray(),
            _redactor.Redact(plan.RawPlan),
            suggestions.Count == 0 ? NothingFound : null);
    }
}
