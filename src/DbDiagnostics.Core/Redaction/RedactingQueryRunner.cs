using System.Globalization;
using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Plans;

namespace DbDiagnostics.Core.Redaction;

/// <summary>Decorator: masks sensitive columns and sensitive values in query results.</summary>
public sealed class RedactingQueryRunner : IQueryRunner
{
    private readonly IQueryRunner _inner;
    private readonly ITextRedactor _redactor;
    private readonly ISensitiveColumnPolicy _columns;

    public RedactingQueryRunner(IQueryRunner inner, ITextRedactor redactor, ISensitiveColumnPolicy columns)
    {
        _inner = inner;
        _redactor = redactor;
        _columns = columns;
    }

    public async Task<QueryResult> RunAsync(string sql, int? maxRows, CancellationToken cancellationToken)
    {
        var result = await _inner.RunAsync(sql, maxRows, cancellationToken).ConfigureAwait(false);
        var sensitive = result.Columns.Select(_columns.IsSensitive).ToArray();
        var rows = result.Rows
            .Select(row => (IReadOnlyList<object?>)row.Select((value, i) => RedactCell(value, sensitive[i])).ToArray())
            .ToArray();
        return result.WithRows(rows);
    }

    private object? RedactCell(object? value, bool sensitiveColumn) => value switch
    {
        null => null,
        _ when sensitiveColumn => RedactionOptions.Mask,
        string text => _redactor.Redact(text),

        // A card number stored in a numeric column is just as sensitive as one stored as text.
        long or decimal => RedactNumber(value),

        // Array elements are cells too.
        object?[] items => items.Select(item => RedactCell(item, sensitiveColumn: false)).ToArray(),
        _ => value,
    };

    private object RedactNumber(object number)
    {
        var text = Convert.ToString(number, CultureInfo.InvariantCulture)!;
        return _redactor.Redact(text) == text ? number : RedactionOptions.Mask;
    }
}
