using System.Globalization;
using DbDiagnostics.Core.Plans;
using DbDiagnostics.Core.Safety;
using DbDiagnostics.Core.Schema;

namespace DbDiagnostics.Core.Indexing;

/// <summary>
/// Heuristic index advisor shared by all engines. The engine-specific parts — finding full scans
/// in a plan and writing the CREATE INDEX text — are injected strategies, so this class only holds
/// the rules: take the table's columns referenced by the scan predicate, equality columns first,
/// then range columns, and drop the suggestion when an existing index already leads with them.
/// </summary>
public sealed class IndexAdvisor : IIndexAdvisor
{
    private const int MaxIndexColumns = 3;
    private const int MaxIdentifierLength = 63;
    private static readonly HashSet<string> EqualityOperators = ["=", "IN", "IS"];

    private static readonly HashSet<string> NotFunctionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "AND", "OR", "NOT", "ON", "WHERE", "WHEN", "THEN", "ELSE", "CASE", "IN", "EXISTS", "ANY", "ALL", "SOME", "HAVING",
    };

    private static readonly HashSet<string> LiteralKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "NULL", "TRUE", "FALSE", "CURRENT_DATE", "CURRENT_TIME", "CURRENT_TIMESTAMP", "LOCALTIME", "LOCALTIMESTAMP",
    };

    private readonly IFullScanDetector _detector;
    private readonly ISchemaInspector _schema;
    private readonly ISqlDialect _dialect;

    public IndexAdvisor(IFullScanDetector detector, ISchemaInspector schema, ISqlDialect dialect)
    {
        _detector = detector;
        _schema = schema;
        _dialect = dialect;
    }

    public async Task<IReadOnlyList<IndexSuggestion>> SuggestAsync(QueryPlan plan, CancellationToken cancellationToken)
    {
        var suggestions = new List<IndexSuggestion>();
        foreach (var finding in _detector.Detect(plan))
        {
            if (string.IsNullOrWhiteSpace(finding.Predicate))
            {
                continue;
            }

            var table = await _schema.DescribeTableAsync(finding.Table, cancellationToken).ConfigureAwait(false);
            if (table is null)
            {
                continue;
            }

            var columns = RankColumns(finding.Predicate, table, _dialect.Syntax, finding.Qualifiers);
            if (columns.Count == 0 || IsCovered(columns, table) || IsDuplicate(columns, table, suggestions))
            {
                continue;
            }

            suggestions.Add(new IndexSuggestion(
                table.QualifiedName,
                columns,
                BuildReason(finding, columns),
                _dialect.CreateIndexStatement(table.QualifiedName, IndexName(table.Name, columns), columns)));
        }

        return suggestions;
    }

    /// <summary>Columns of <paramref name="table"/> referenced in the predicate, equality matches first.</summary>
    internal static IReadOnlyList<string> RankColumns(
        string predicate, TableInfo table, SqlSyntax syntax, IReadOnlyCollection<string>? qualifiers = null)
    {
        IReadOnlyList<SqlToken> tokens;
        try
        {
            tokens = SqlLexer.Tokenize(predicate, syntax);
        }
        catch (SqlSyntaxException)
        {
            return [];
        }

        var known = table.Columns.ToDictionary(c => c.Name, c => c.Name, StringComparer.OrdinalIgnoreCase);
        var equality = new List<string>();
        var range = new List<string>();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (!tokens[i].IsIdentifier || !known.TryGetValue(tokens[i].Text, out var column))
            {
                continue;
            }

            // Skip "column(" (a function call) and the qualifier in "alias.column".
            if (i + 1 < tokens.Count && (tokens[i + 1].IsSymbol("(") || tokens[i + 1].IsSymbol(".")))
            {
                continue;
            }

            if (!BelongsToTable(tokens, i, qualifiers) || IsFunctionArgument(tokens, i))
            {
                continue;
            }

            var role = Classify(tokens, i);
            if (role == ComparisonRole.Join)
            {
                continue;
            }

            var target = role == ComparisonRole.Equality ? equality : range;
            if (!equality.Contains(column, StringComparer.OrdinalIgnoreCase) && !range.Contains(column, StringComparer.OrdinalIgnoreCase))
            {
                target.Add(column);
            }
        }

        return equality.Concat(range).Take(MaxIndexColumns).ToArray();
    }

    // "lower(col) = x", "date_trunc('day', col) = x" or "lower((col)::text)" in a PostgreSQL plan cannot
    // use a plain index on col: a column anywhere inside a function call's parentheses is ignored.
    private static bool IsFunctionArgument(IReadOnlyList<SqlToken> tokens, int index)
    {
        var depth = 0;
        for (var i = index - 1; i >= 1; i--)
        {
            if (tokens[i].IsSymbol(")"))
            {
                depth++;
            }
            else if (tokens[i].IsSymbol("(") && depth-- == 0)
            {
                var opener = tokens[i - 1];
                if (opener.Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier && !NotFunctionNames.Contains(opener.Text))
                {
                    return true;
                }

                depth = 0;
            }
        }

        return false;
    }

    // "q.column" counts only when q names the scanned table; unqualified columns always count.
    private static bool BelongsToTable(IReadOnlyList<SqlToken> tokens, int index, IReadOnlyCollection<string>? qualifiers) =>
        qualifiers is null
        || index < 2
        || !tokens[index - 1].IsSymbol(".")
        || qualifiers.Contains(tokens[index - 2].Text, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// "col = x", "col IN (...)", "col IS NULL" and the mirrored "x = col" are equality filters;
    /// "a.col = b.col" is a join condition, which does not reduce the rows read from this table.
    /// </summary>
    private static ComparisonRole Classify(IReadOnlyList<SqlToken> tokens, int index)
    {
        var operandStart = IsQualified(tokens, index) ? index - 2 : index;
        var (after, afterOperand) = ReadOperatorForward(tokens, index + 1);
        var (before, beforeOperand) = ReadOperatorBackward(tokens, operandStart - 1);

        if ((after == "=" && IsColumnStart(tokens, afterOperand)) || (before == "=" && IsColumnEnd(tokens, beforeOperand)))
        {
            return ComparisonRole.Join;
        }

        return EqualityOperators.Contains(after) || before == "=" ? ComparisonRole.Equality : ComparisonRole.Range;
    }

    // Multi-character operators such as ">=" or "<>" arrive as consecutive symbol tokens. PostgreSQL
    // plans wrap columns in parentheses and casts — "((email)::text = 'x'::text)" — so those are skipped.
    private static (string Operator, int Operand) ReadOperatorForward(IReadOnlyList<SqlToken> tokens, int i)
    {
        while (i < tokens.Count && (tokens[i].IsSymbol(")") || IsCast(tokens, i)))
        {
            i += tokens[i].IsSymbol(")") ? 1 : SkipCast(tokens, i);
        }

        if (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Word)
        {
            return (tokens[i].Text.ToUpperInvariant(), i + 1);
        }

        var op = string.Empty;
        for (; i < tokens.Count && IsOperatorSymbol(tokens[i]); i++)
        {
            op += tokens[i].Text;
        }

        while (i < tokens.Count && tokens[i].IsSymbol("("))
        {
            i++;
        }

        return (op, i);
    }

    private static (string Operator, int Operand) ReadOperatorBackward(IReadOnlyList<SqlToken> tokens, int i)
    {
        while (i >= 0 && tokens[i].IsSymbol("("))
        {
            i--;
        }

        var op = string.Empty;
        for (; i >= 0 && IsOperatorSymbol(tokens[i]); i--)
        {
            op = tokens[i].Text + op;
        }

        while (i >= 0 && tokens[i].IsSymbol(")"))
        {
            i--;
        }

        return (op, i);
    }

    private static bool IsOperatorSymbol(SqlToken token) =>
        token.Kind == SqlTokenKind.Symbol && !token.IsSymbol("(") && !token.IsSymbol(")") && !token.IsSymbol(".");

    private static bool IsQualified(IReadOnlyList<SqlToken> tokens, int index) =>
        index >= 2 && tokens[index - 1].IsSymbol(".") && tokens[index - 2].IsIdentifier;

    // A column reference (bare or qualified) starts at index, as opposed to a literal or a function call.
    private static bool IsColumnStart(IReadOnlyList<SqlToken> tokens, int index) =>
        index < tokens.Count
        && tokens[index].IsIdentifier
        && !LiteralKeywords.Contains(tokens[index].Text)
        && !(index + 1 < tokens.Count && tokens[index + 1].IsSymbol("("));

    // A column reference ends at index, as opposed to a literal or the type name of a cast.
    private static bool IsColumnEnd(IReadOnlyList<SqlToken> tokens, int index) =>
        index >= 0
        && tokens[index].IsIdentifier
        && !LiteralKeywords.Contains(tokens[index].Text)
        && !(index >= 1 && tokens[index - 1].IsSymbol(":"));

    private static bool IsCast(IReadOnlyList<SqlToken> tokens, int index) =>
        index + 1 < tokens.Count && tokens[index].IsSymbol(":") && tokens[index + 1].IsSymbol(":");

    // "::character varying" — the type name may span several words.
    private static int SkipCast(IReadOnlyList<SqlToken> tokens, int index)
    {
        var i = index + 2;
        while (i < tokens.Count && tokens[i].Kind == SqlTokenKind.Word)
        {
            i++;
        }

        return i - index;
    }

    // An existing index that already leads with the first suggested column makes the suggestion moot.
    private static bool IsCovered(IReadOnlyList<string> columns, TableInfo table) =>
        table.Indexes.Any(index =>
            index.Columns.Count > 0 && string.Equals(index.Columns[0], columns[0], StringComparison.OrdinalIgnoreCase));

    private static bool IsDuplicate(IReadOnlyList<string> columns, TableInfo table, List<IndexSuggestion> existing) =>
        existing.Any(s => s.Table == table.QualifiedName && s.Columns.SequenceEqual(columns, StringComparer.OrdinalIgnoreCase));

    private static string BuildReason(FullScanFinding finding, IReadOnlyList<string> columns)
    {
        var rows = finding.RowsRead is { } r ? string.Create(CultureInfo.InvariantCulture, $" reading ~{r:N0} rows") : string.Empty;
        return $"Full scan of {finding.Table}{rows} ({finding.Evidence}); an index on ({string.Join(", ", columns)}) lets the predicate use an index lookup.";
    }

    internal static string IndexName(string table, IReadOnlyList<string> columns)
    {
        var raw = $"ix_{table}_{string.Join("_", columns)}".ToLowerInvariant();
        var safe = new string(raw.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        return safe.Length <= MaxIdentifierLength ? safe : safe[..MaxIdentifierLength];
    }

    private enum ComparisonRole
    {
        Equality,
        Range,
        Join,
    }
}
