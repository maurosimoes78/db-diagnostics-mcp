namespace DbDiagnostics.Core.Schema;

public static class SqlIdentifier
{
    /// <summary>Standard SQL double-quoted identifier (understood by PostgreSQL and SQLite).</summary>
    public static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
