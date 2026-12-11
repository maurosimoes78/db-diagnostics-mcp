namespace DbDiagnostics.Core.Safety;

public sealed class SafetyOptions
{
    public int MaxSqlLength { get; set; } = 20_000;

    /// <summary>Extra keywords to block on top of <see cref="ForbiddenKeywordRule.DefaultKeywords"/>.</summary>
    public List<string> AdditionalForbiddenKeywords { get; set; } = [];

    /// <summary>Extra functions to block on top of <see cref="DeniedFunctionList.DefaultFunctions"/>.</summary>
    public List<string> AdditionalDeniedFunctions { get; set; } = [];
}

public sealed record SqlValidationResult(bool IsValid, string? Reason)
{
    public static readonly SqlValidationResult Valid = new(true, null);

    public static SqlValidationResult Rejected(string reason) => new(false, reason);
}

/// <summary>
/// Static validation of user supplied SQL, tokenized with the target engine's syntax. Runs the
/// rules in order and stops at the first rejection (Chain of Responsibility). This is the first line
/// of defence; every <see cref="Execution.IReadOnlySession"/> also makes the engine itself refuse
/// a second statement and any write.
/// </summary>
public sealed class SqlGuard
{
    private readonly IReadOnlyList<ISqlRule> _rules;
    private readonly SqlSyntax _syntax;

    public SqlGuard(IEnumerable<ISqlRule> rules, SqlSyntax syntax)
    {
        _rules = rules.ToArray();
        _syntax = syntax;
    }

    public static SqlGuard CreateDefault(SafetyOptions options, SqlSyntax syntax) => new(
    [
        new MaxLengthRule(options.MaxSqlLength),
        new NotEmptyRule(),
        new SingleStatementRule(),
        new BalancedParenthesesRule(),
        new ReadOnlyLeadingKeywordRule(),
        new LockingClauseRule(),
        new ForbiddenKeywordRule(ForbiddenKeywordRule.DefaultKeywords.Concat(options.AdditionalForbiddenKeywords)),
        new DeniedFunctionRule(DeniedFunctionList.FromOptions(options)),
    ],
    syntax);

    public SqlValidationResult Validate(string? sql) => Check(sql).Result;

    /// <summary>Validates and returns the statement without trailing semicolons, ready to embed.</summary>
    public string EnsureValid(string? sql)
    {
        var (result, tokens) = Check(sql);
        if (!result.IsValid)
        {
            throw new SqlRejectedException(result.Reason!);
        }

        // Cut at the first trailing semicolon, which also drops any comment that follows it.
        var end = tokens.Count;
        while (end > 0 && tokens[end - 1].Kind == SqlTokenKind.Semicolon)
        {
            end--;
        }

        return (end < tokens.Count ? sql![..tokens[end].Position] : sql!).Trim();
    }

    private (SqlValidationResult Result, IReadOnlyList<SqlToken> Tokens) Check(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return (SqlValidationResult.Rejected("statement is empty."), []);
        }

        IReadOnlyList<SqlToken> tokens;
        try
        {
            tokens = SqlLexer.Tokenize(sql, _syntax);
        }
        catch (SqlSyntaxException ex)
        {
            return (SqlValidationResult.Rejected(ex.Message), []);
        }

        var statement = new SqlStatement(sql, tokens);
        foreach (var rule in _rules)
        {
            var reason = rule.Check(statement);
            if (reason is not null)
            {
                return (SqlValidationResult.Rejected(reason), tokens);
            }
        }

        return (SqlValidationResult.Valid, tokens);
    }
}
