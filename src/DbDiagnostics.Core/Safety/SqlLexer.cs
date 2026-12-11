using System.Text;

namespace DbDiagnostics.Core.Safety;

/// <summary>
/// A small SQL tokenizer that follows the lexical rules of one engine (<see cref="SqlSyntax"/>) closely
/// enough to tell keywords apart from string literals, quoted identifiers and comments. Comments are
/// dropped, so a keyword hidden inside a comment or a literal never reaches the safety rules.
/// </summary>
public static class SqlLexer
{
    public static IReadOnlyList<SqlToken> Tokenize(string sql, SqlSyntax syntax)
    {
        ArgumentNullException.ThrowIfNull(syntax);
        ArgumentNullException.ThrowIfNull(sql);
        var tokens = new List<SqlToken>();
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            var next = Peek(sql, i + 1);
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '-' && next == '-')
            {
                i = SkipLineComment(sql, i, syntax.CarriageReturnEndsLineComment);
            }
            else if (c == '/' && next == '*')
            {
                i = SkipBlockComment(sql, i, syntax.NestedBlockComments);
            }
            else if (syntax.UnicodeEscapes && c is 'U' or 'u' && next == '&' && Peek(sql, i + 2) is '"' or '\'' && !IsWordPart(Peek(sql, i - 1)))
            {
                throw new SqlSyntaxException("Unicode-escaped names and strings (U&\"...\") are not accepted.");
            }
            else if (c == '\'')
            {
                i = ReadQuoted(sql, i, '\'', SqlTokenKind.StringLiteral, backslashEscapes: false, tokens);
            }
            else if (syntax.EscapeStringPrefix && c is 'E' or 'e' && next == '\'' && !IsWordPart(Peek(sql, i - 1)))
            {
                i = ReadQuoted(sql, i + 1, '\'', SqlTokenKind.StringLiteral, backslashEscapes: true, tokens);
            }
            else if (c == '"' || (syntax.BracketAndBacktickIdentifiers && c == '`'))
            {
                i = ReadQuoted(sql, i, c, SqlTokenKind.QuotedIdentifier, backslashEscapes: false, tokens);
            }
            else if (syntax.BracketAndBacktickIdentifiers && c == '[')
            {
                i = ReadBracketIdentifier(sql, i, tokens);
            }
            else if (c == '$' && syntax.DollarQuotedStrings)
            {
                i = ReadDollar(sql, i, tokens);
            }
            else if (syntax.NamedParameters && IsNamedParameterStart(sql, i))
            {
                var start = i;
                i = ReadWhile(sql, i + 1, IsWordPart, out var name);
                tokens.Add(new SqlToken(SqlTokenKind.Parameter, c + name, start));
            }
            else if (IsWordStart(c))
            {
                var start = i;
                i = ReadWhile(sql, i, IsWordPart, out var word);
                tokens.Add(new SqlToken(SqlTokenKind.Word, word, start));
            }
            else if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(next)))
            {
                var start = i;
                i = ReadWhile(sql, i, ch => char.IsAsciiDigit(ch) || ch is '.' or 'e' or 'E', out var number);
                tokens.Add(new SqlToken(SqlTokenKind.Number, number, start));
            }
            else if (c == ';')
            {
                tokens.Add(new SqlToken(SqlTokenKind.Semicolon, ";", i));
                i++;
            }
            else
            {
                tokens.Add(new SqlToken(SqlTokenKind.Symbol, c.ToString(), i));
                i++;
            }
        }

        return tokens;
    }

    private static char Peek(string sql, int index) => index >= 0 && index < sql.Length ? sql[index] : '\0';

    // Both engines accept any non-ASCII character in identifiers (and PostgreSQL in dollar-quote tags);
    // treating them as anything else would let the two lexers disagree about where a token ends.
    private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_' || c >= '\u0080';

    private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' || c >= '\u0080';

    // SQLite bind parameters "@name", ":name" and "$name". In PostgreSQL "@" is an operator and "::" a cast.
    private static bool IsNamedParameterStart(string sql, int index) =>
        sql[index] is '@' or ':' or '$'
        && IsWordStart(Peek(sql, index + 1))
        && Peek(sql, index - 1) != ':';

    private static int ReadWhile(string sql, int index, Func<char, bool> predicate, out string text)
    {
        var start = index;
        while (index < sql.Length && predicate(sql[index]))
        {
            index++;
        }

        text = sql[start..index];
        return index;
    }

    // PostgreSQL ends a "--" comment at CR or LF; SQLite only at LF.
    private static int SkipLineComment(string sql, int index, bool carriageReturnEnds)
    {
        var end = carriageReturnEnds ? sql.IndexOfAny(['\n', '\r'], index) : sql.IndexOf('\n', index);
        return end < 0 ? sql.Length : end + 1;
    }

    // PostgreSQL block comments nest and SQLite ones do not; getting this wrong in either direction
    // lets "/* /* */ ; DROP ... -- */" hide or reveal a second statement.
    private static int SkipBlockComment(string sql, int index, bool nested)
    {
        if (!nested)
        {
            var end = sql.IndexOf("*/", index + 2, StringComparison.Ordinal);
            return end < 0 ? throw new SqlSyntaxException("Unterminated block comment.") : end + 2;
        }

        var depth = 0;
        while (index < sql.Length)
        {
            if (sql[index] == '/' && Peek(sql, index + 1) == '*')
            {
                depth++;
                index += 2;
            }
            else if (sql[index] == '*' && Peek(sql, index + 1) == '/')
            {
                depth--;
                index += 2;
                if (depth == 0)
                {
                    return index;
                }
            }
            else
            {
                index++;
            }
        }

        throw new SqlSyntaxException("Unterminated block comment.");
    }

    private static int ReadQuoted(
        string sql, int index, char quote, SqlTokenKind kind, bool backslashEscapes, List<SqlToken> tokens)
    {
        var start = index;
        var text = new StringBuilder();
        index++;
        while (index < sql.Length)
        {
            var c = sql[index];
            if (backslashEscapes && c == '\\' && index + 1 < sql.Length)
            {
                text.Append(sql[index + 1]);
                index += 2;
                continue;
            }

            if (c == quote)
            {
                if (Peek(sql, index + 1) == quote)
                {
                    text.Append(quote);
                    index += 2;
                    continue;
                }

                tokens.Add(new SqlToken(kind, text.ToString(), start));
                return index + 1;
            }

            text.Append(c);
            index++;
        }

        throw new SqlSyntaxException($"Unterminated quoted text starting at position {start}.");
    }

    private static int ReadBracketIdentifier(string sql, int index, List<SqlToken> tokens)
    {
        var end = sql.IndexOf(']', index + 1);
        if (end < 0)
        {
            throw new SqlSyntaxException($"Unterminated bracket identifier starting at position {index}.");
        }

        tokens.Add(new SqlToken(SqlTokenKind.QuotedIdentifier, sql[(index + 1)..end], index));
        return end + 1;
    }

    // Positional parameters ($1) and PostgreSQL dollar-quoted strings ($tag$ ... $tag$).
    private static int ReadDollar(string sql, int index, List<SqlToken> tokens)
    {
        if (char.IsAsciiDigit(Peek(sql, index + 1)))
        {
            var afterDigits = ReadWhile(sql, index + 1, char.IsAsciiDigit, out var digits);
            tokens.Add(new SqlToken(SqlTokenKind.Parameter, "$" + digits, index));
            return afterDigits;
        }

        var tagEnd = ReadWhile(sql, index + 1, c => char.IsLetterOrDigit(c) || c == '_' || c >= '\u0080', out _);
        if (Peek(sql, tagEnd) != '$')
        {
            tokens.Add(new SqlToken(SqlTokenKind.Symbol, "$", index));
            return index + 1;
        }

        var delimiter = sql[index..(tagEnd + 1)];
        var bodyStart = tagEnd + 1;
        var close = sql.IndexOf(delimiter, bodyStart, StringComparison.Ordinal);
        if (close < 0)
        {
            throw new SqlSyntaxException($"Unterminated dollar-quoted string starting at position {index}.");
        }

        tokens.Add(new SqlToken(SqlTokenKind.StringLiteral, sql[bodyStart..close], index));
        return close + delimiter.Length;
    }
}
