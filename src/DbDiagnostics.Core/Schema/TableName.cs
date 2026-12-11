namespace DbDiagnostics.Core.Schema;

/// <summary>A table reference split into an optional schema and a name.</summary>
public readonly record struct TableName(string? Schema, string Name)
{
    public static TableName Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DiagnosticsException("A table name is required.");
        }

        var parts = value.Trim().Split('.', 2);
        return parts.Length == 2
            ? new TableName(Unquote(parts[0]), Unquote(parts[1]))
            : new TableName(null, Unquote(parts[0]));
    }

    private static string Unquote(string part)
    {
        var trimmed = part.Trim();
        return trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"'
            ? trimmed[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal)
            : trimmed;
    }
}
