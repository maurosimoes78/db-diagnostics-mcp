namespace DbDiagnostics.Core.Safety;

public enum SqlTokenKind
{
    Word,
    QuotedIdentifier,
    StringLiteral,
    Number,
    Parameter,
    Symbol,
    Semicolon,
}

public static class SqlTokens
{
    /// <summary>Every identifier immediately followed by "(" — the names a statement calls.</summary>
    public static IEnumerable<SqlToken> CalledFunctions(IReadOnlyList<SqlToken> tokens)
    {
        for (var i = 0; i < tokens.Count - 1; i++)
        {
            if (tokens[i].IsIdentifier && tokens[i + 1].IsSymbol("("))
            {
                yield return tokens[i];
            }
        }
    }
}

public readonly record struct SqlToken(SqlTokenKind Kind, string Text, int Position)
{
    public bool IsWord(string word) =>
        Kind == SqlTokenKind.Word && string.Equals(Text, word, StringComparison.OrdinalIgnoreCase);

    public bool IsSymbol(string symbol) => Kind == SqlTokenKind.Symbol && Text == symbol;

    /// <summary>True for anything that can name a column or table (bare or quoted).</summary>
    public bool IsIdentifier => Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier;
}
