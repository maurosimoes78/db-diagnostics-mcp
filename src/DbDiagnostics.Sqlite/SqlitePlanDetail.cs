using System.Text.RegularExpressions;

namespace DbDiagnostics.Sqlite;

/// <summary>
/// Parses one EXPLAIN QUERY PLAN detail line, e.g. "SCAN orders", "SCAN TABLE orders AS o",
/// "SEARCH c USING INDEX ix_customers_email (email=?)" or "SCAN o USING COVERING INDEX ix".
/// </summary>
internal sealed partial record SqlitePlanDetail(string? Verb, string? Relation, string? Alias, string? IndexName)
{
    public bool IsFullTableScan =>
        Verb == "SCAN" && Relation is not null && IndexName is null;

    public static SqlitePlanDetail Parse(string detail)
    {
        var match = DetailRegex().Match(detail);
        if (!match.Success)
        {
            return new SqlitePlanDetail(null, null, null, null);
        }

        var index = match.Groups["index"].Success ? match.Groups["index"].Value
            : match.Groups["pk"].Success ? "INTEGER PRIMARY KEY"
            : null;
        return new SqlitePlanDetail(
            match.Groups["verb"].Value.ToUpperInvariant(),
            match.Groups["rel"].Value,
            match.Groups["alias"].Success ? match.Groups["alias"].Value : null,
            index);
    }

    // "CTE", "SUBQUERY" and "(subquery-1)" sources are not tables and are deliberately not matched.
    [GeneratedRegex(
        @"^(?<verb>SCAN|SEARCH)\s+(?:TABLE\s+)?(?!CTE\s|\(|SUBQUERY\s|CONSTANT\s)(?<rel>[^\s()]+)(?:\s+AS\s+(?<alias>\S+))?(?:\s+USING\s+(?:(?:COVERING\s+|AUTOMATIC\s+(?:COVERING\s+|PARTIAL\s+COVERING\s+)?)?INDEX\s+(?<index>\S+)|(?<pk>INTEGER\s+PRIMARY\s+KEY)|ROWID))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        1000)]
    private static partial Regex DetailRegex();
}
