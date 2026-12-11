using DbDiagnostics.Core.Safety;

namespace DbDiagnostics.Sqlite;

/// <summary>
/// Lightweight analysis of the query text. SQLite plans do not carry the filter expressions,
/// so the predicates (WHERE / ON clauses) and table aliases are recovered from the SQL itself.
/// </summary>
internal static class SqlTextAnalysis
{
    private static readonly HashSet<string> ClauseTerminators = new(StringComparer.OrdinalIgnoreCase)
    {
        "GROUP", "ORDER", "LIMIT", "OFFSET", "HAVING", "WINDOW", "UNION", "EXCEPT", "INTERSECT",
        "JOIN", "LEFT", "RIGHT", "INNER", "OUTER", "CROSS", "FULL", "NATURAL", "WHERE", "RETURNING",
    };

    private static readonly HashSet<string> NotAnAlias = new(ClauseTerminators, StringComparer.OrdinalIgnoreCase)
    {
        "ON", "USING", "AS", "INDEXED", "NOT", "SELECT", "FROM",
    };

    /// <summary>Text of every WHERE and ON clause, joined with AND.</summary>
    public static string Predicates(string sql)
    {
        var tokens = SqlLexer.Tokenize(sql, SqlSyntax.Sqlite);
        var parts = new List<string>();
        var depth = 0;
        int? start = null;
        var startDepth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var closesClause = start is not null
                && ((token.IsSymbol(")") && depth == startDepth)
                    || (depth == startDepth && (token.Kind == SqlTokenKind.Semicolon || (token.Kind == SqlTokenKind.Word && ClauseTerminators.Contains(token.Text)) || token.IsWord("ON"))));
            if (closesClause)
            {
                parts.Add(sql[start!.Value..token.Position]);
                start = null;
            }

            if (token.IsSymbol("("))
            {
                depth++;
            }
            else if (token.IsSymbol(")"))
            {
                depth--;
            }

            if (start is null && (token.IsWord("WHERE") || token.IsWord("ON")) && i + 1 < tokens.Count)
            {
                start = tokens[i + 1].Position;
                startDepth = depth;
            }
        }

        if (start is not null)
        {
            parts.Add(sql[start.Value..]);
        }

        return string.Join(" AND ", parts.Select(p => p.Trim()).Where(p => p.Length > 0));
    }

    /// <summary>Maps every name a table is known by in the query (alias or bare name) to the table name.</summary>
    public static IReadOnlyDictionary<string, string> TableAliases(string sql)
    {
        var tokens = SqlLexer.Tokenize(sql, SqlSyntax.Sqlite);
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < tokens.Count - 1; i++)
        {
            if (!(tokens[i].IsWord("FROM") || tokens[i].IsWord("JOIN")) || !tokens[i + 1].IsIdentifier)
            {
                continue;
            }

            var j = i + 1;
            var table = tokens[j].Text;
            if (j + 2 < tokens.Count && tokens[j + 1].IsSymbol(".") && tokens[j + 2].IsIdentifier)
            {
                j += 2;
                table = tokens[j].Text;
            }

            aliases[table] = table;
            var next = j + 1;
            if (next < tokens.Count && tokens[next].IsWord("AS"))
            {
                next++;
            }

            if (next < tokens.Count && tokens[next].IsIdentifier && !NotAnAlias.Contains(tokens[next].Text))
            {
                aliases[tokens[next].Text] = table;
            }
        }

        return aliases;
    }
}
