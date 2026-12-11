namespace DbDiagnostics.Core.Safety;

/// <summary>A tokenized statement handed to every <see cref="ISqlRule"/>.</summary>
public sealed record SqlStatement(string Text, IReadOnlyList<SqlToken> Tokens);

/// <summary>
/// One link of the validation chain (Chain of Responsibility): returns a reason to reject,
/// or null to let the next rule look at the statement.
/// </summary>
public interface ISqlRule
{
    string? Check(SqlStatement statement);
}

public sealed class MaxLengthRule : ISqlRule
{
    private readonly int _maxLength;

    public MaxLengthRule(int maxLength) => _maxLength = maxLength;

    public string? Check(SqlStatement statement) =>
        statement.Text.Length > _maxLength
            ? $"statement is longer than {_maxLength} characters."
            : null;
}

public sealed class NotEmptyRule : ISqlRule
{
    public string? Check(SqlStatement statement) =>
        statement.Tokens.Any(t => t.Kind != SqlTokenKind.Semicolon) ? null : "statement is empty.";
}

/// <summary>Only one statement: a semicolon may appear only at the very end.</summary>
public sealed class SingleStatementRule : ISqlRule
{
    public string? Check(SqlStatement statement)
    {
        var lastMeaningful = statement.Tokens.Count - 1;
        while (lastMeaningful >= 0 && statement.Tokens[lastMeaningful].Kind == SqlTokenKind.Semicolon)
        {
            lastMeaningful--;
        }

        for (var i = 0; i < lastMeaningful; i++)
        {
            if (statement.Tokens[i].Kind == SqlTokenKind.Semicolon)
            {
                return "only a single statement is allowed.";
            }
        }

        return null;
    }
}

/// <summary>
/// Parentheses must balance and never close more than they opened; otherwise a statement could
/// break out of the sub-query the runner wraps it in.
/// </summary>
public sealed class BalancedParenthesesRule : ISqlRule
{
    public string? Check(SqlStatement statement)
    {
        var depth = 0;
        foreach (var token in statement.Tokens)
        {
            depth += token.IsSymbol("(") ? 1 : token.IsSymbol(")") ? -1 : 0;
            if (depth < 0)
            {
                return "unbalanced parentheses.";
            }
        }

        return depth == 0 ? null : "unbalanced parentheses.";
    }
}

/// <summary>Allow-list of statement types: the statement must start with SELECT or WITH.</summary>
public sealed class ReadOnlyLeadingKeywordRule : ISqlRule
{
    private static readonly string[] Allowed = ["SELECT", "WITH"];

    public string? Check(SqlStatement statement)
    {
        var first = statement.Tokens.FirstOrDefault(t => !t.IsSymbol("("));
        return Allowed.Any(first.IsWord)
            ? null
            : $"only SELECT statements are allowed (found '{first.Text}').";
    }
}

/// <summary>
/// Blocks keywords that write or change state anywhere in the statement — for example a
/// data-modifying CTE (<c>WITH x AS (DELETE ...)</c>) or <c>SELECT ... INTO</c>.
/// </summary>
public sealed class ForbiddenKeywordRule : ISqlRule
{
    // Statement-level verbs that cannot start an accepted statement are already excluded by the
    // single-statement and leading-keyword rules; this list targets what can hide inside a SELECT
    // (data-modifying CTEs, SELECT INTO) plus transaction control, kept short to avoid rejecting
    // ordinary column names.
    public static readonly IReadOnlyCollection<string> DefaultKeywords =
    [
        "INSERT", "UPDATE", "DELETE", "MERGE", "INTO", "TRUNCATE", "DROP", "ALTER", "CREATE", "GRANT",
        "REVOKE", "COPY", "CALL", "EXECUTE", "VACUUM", "PRAGMA", "ATTACH", "DETACH", "COMMIT", "ROLLBACK",
        "SAVEPOINT",
    ];

    private readonly HashSet<string> _keywords;

    public ForbiddenKeywordRule(IEnumerable<string> keywords) =>
        _keywords = new HashSet<string>(keywords, StringComparer.OrdinalIgnoreCase);

    public string? Check(SqlStatement statement)
    {
        var hit = statement.Tokens.FirstOrDefault(t => t.Kind == SqlTokenKind.Word && _keywords.Contains(t.Text));
        return hit.Text is null ? null : $"keyword '{hit.Text.ToUpperInvariant()}' is not allowed.";
    }
}

/// <summary>Blocks row-locking clauses (FOR UPDATE / FOR SHARE / FOR NO KEY UPDATE / FOR KEY SHARE).</summary>
public sealed class LockingClauseRule : ISqlRule
{
    private static readonly string[] LockStrengths = ["UPDATE", "SHARE", "NO", "KEY"];

    public string? Check(SqlStatement statement)
    {
        var tokens = statement.Tokens;
        for (var i = 0; i < tokens.Count - 1; i++)
        {
            if (tokens[i].IsWord("FOR") && LockStrengths.Any(tokens[i + 1].IsWord))
            {
                return "row-locking clauses are not allowed.";
            }
        }

        return null;
    }
}

/// <summary>Blocks calls whose function name the <see cref="IFunctionPolicy"/> denies.</summary>
public sealed class DeniedFunctionRule : ISqlRule
{
    private readonly IFunctionPolicy _policy;

    public DeniedFunctionRule(IFunctionPolicy policy) => _policy = policy;

    public string? Check(SqlStatement statement)
    {
        var denied = SqlTokens.CalledFunctions(statement.Tokens).FirstOrDefault(t => _policy.IsDenied(t.Text));
        return denied.Text is null ? null : $"function '{denied.Text}' is not allowed.";
    }
}
