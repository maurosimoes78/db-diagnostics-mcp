using System.Collections;
using System.Data;
using System.Data.Common;
using System.Globalization;

namespace DbDiagnostics.Core.Execution;

/// <summary>Engine-agnostic runner: the engine specifics are delegated to <see cref="IReadOnlySession"/>.</summary>
public sealed class QueryRunner : IQueryRunner
{
    private readonly IReadOnlySession _session;
    private readonly ExecutionLimits _limits;
    private readonly IStatementAuditor _auditor;

    public QueryRunner(IReadOnlySession session, ExecutionLimits limits, IStatementAuditor? auditor = null)
    {
        _session = session;
        _limits = limits;
        _auditor = auditor ?? NoStatementAudit.Instance;
    }

    public Task<QueryResult> RunAsync(string sql, int? maxRows, CancellationToken cancellationToken)
    {
        var limit = _limits.EffectiveRowLimit(maxRows);
        return _session.RunAsync(
            async (command, ct) =>
            {
                var limited = LimitRows(sql, limit + 1);
                await _auditor.AuditAsync(command, limited, ct).ConfigureAwait(false);
                command.Parameters.Clear();
                command.CommandText = limited;
                // Sequential access lets text be read in a bounded chunk instead of materialising a huge value.
                await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct).ConfigureAwait(false);
                var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
                var rows = new List<IReadOnlyList<object?>>();
                var truncated = false;
                var budget = _limits.MaxResultCharacters;
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    if (rows.Count == limit || budget <= 0)
                    {
                        truncated = true;
                        break;
                    }

                    rows.Add(ReadRow(reader, Math.Clamp(_limits.MaxCellLength, 16, 1_000_000), ref budget, ref truncated));
                }

                return new QueryResult(columns, rows, limit, truncated);
            },
            cancellationToken);
    }

    /// <summary>
    /// Lets the database stop producing rows early instead of streaming (and the driver draining)
    /// a large result. The newlines keep a trailing line comment from swallowing the wrapper.
    /// </summary>
    internal static string LimitRows(string sql, int rows) =>
        string.Create(CultureInfo.InvariantCulture, $"SELECT * FROM (\n{sql}\n) AS limited_query LIMIT {rows}");

    private static object?[] ReadRow(DbDataReader reader, int maxCellLength, ref int budget, ref bool truncated)
    {
        var values = new object?[reader.FieldCount];
        for (var i = 0; i < values.Length; i++)
        {
            var value = reader.IsDBNull(i) ? null : ReadValue(reader, i, maxCellLength);
            values[i] = value;
            budget -= Size(value);
            truncated |= IsCut(value);
        }

        return values;
    }

    private static object? ReadValue(DbDataReader reader, int ordinal, int maxCellLength)
    {
        try
        {
            var type = reader.GetFieldType(ordinal);
            if (type == typeof(string))
            {
                return ReadText(reader, ordinal, maxCellLength);
            }

            if (type == typeof(byte[]))
            {
                return $"<{reader.GetBytes(ordinal, 0, null, 0, 0)} bytes>";
            }

            return ToCappedValue(reader.GetValue(ordinal), maxCellLength);
        }
        catch (Exception ex) when (ex is InvalidCastException or OverflowException or NotSupportedException)
        {
            // e.g. an interval with months, a numeric NaN, a date before year 1 or an array holding NULLs:
            // still worth showing the row.
            return $"<{reader.GetDataTypeName(ordinal)} value not representable here; cast it to text>";
        }
    }

    // Text is read in a bounded chunk; types that report string but have no character reader (an
    // unmapped enum, for instance) are read whole instead, then cut.
    private static string ReadText(DbDataReader reader, int ordinal, int maxCellLength)
    {
        var buffer = new char[maxCellLength + 1];
        int read;
        try
        {
            read = (int)reader.GetChars(ordinal, 0, buffer, 0, buffer.Length);
        }
        catch (Exception ex) when (ex is InvalidCastException or NotSupportedException)
        {
            var text = reader.GetFieldValue<string>(ordinal);
            return text.Length > maxCellLength ? text[..maxCellLength] + TruncatedMarker : text;
        }

        return read > maxCellLength ? new string(buffer, 0, maxCellLength) + TruncatedMarker : new string(buffer, 0, read);
    }

    private const string TruncatedMarker = "…[truncated]";

    /// <summary>Keeps values JSON friendly: primitives pass through, binary is summarised, the rest is stringified.</summary>
    internal static object? ToPortableValue(object? value) => value switch
    {
        null => null,
        // JSON has no NaN or infinity, so non-finite numbers travel as text.
        double d when !double.IsFinite(d) => d.ToString(CultureInfo.InvariantCulture),
        float f when !float.IsFinite(f) => f.ToString(CultureInfo.InvariantCulture),
        string or bool or byte or short or int or long or float or double or decimal => value,
        DateTime or DateTimeOffset or Guid => value,
        byte[] bytes => $"<{bytes.Length} bytes>",

        // Arrays (int[], text[], int[,]...) keep their elements, and their shape, rather than becoming a type name.
        Array { Rank: > 1 } grid => Nested(grid, dimension: 0, []),
        IEnumerable items => items.Cast<object?>().Select(ToPortableValue).ToArray(),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    /// <summary>A provider value made JSON friendly and cut to the cell limit.</summary>
    internal static object? ToCappedValue(object? value, int maxCellLength) => Cap(ToPortableValue(value), maxCellLength);

    // A multi-dimensional array as nested arrays, one level per dimension.
    private static object?[] Nested(Array grid, int dimension, int[] prefix) =>
        Enumerable.Range(grid.GetLowerBound(dimension), grid.GetLength(dimension))
            .Select(index =>
            {
                int[] indices = [.. prefix, index];
                return dimension == grid.Rank - 1 ? ToPortableValue(grid.GetValue(indices)) : Nested(grid, dimension + 1, indices);
            })
            .ToArray();

    // Long text is cut; an array keeps the elements that fit and ends with the marker.
    private static object? Cap(object? value, int maxCellLength)
    {
        switch (value)
        {
            case string text when text.Length > maxCellLength:
                return text[..maxCellLength] + TruncatedMarker;
            case object?[] items:
                var kept = new List<object?>();
                var used = 0;
                foreach (var item in items)
                {
                    var capped = Cap(item, maxCellLength);
                    used += Size(capped);

                    // The first element is always kept (already cut on its own), so a long one is not lost.
                    if (used > maxCellLength && kept.Count > 0)
                    {
                        kept.Add(TruncatedMarker);
                        break;
                    }

                    kept.Add(capped);
                }

                return kept.ToArray();
            default:
                return value;
        }
    }

    private static int Size(object? value) => value switch
    {
        null => 4,
        string text => text.Length,
        object?[] items => items.Sum(Size) + 2,
        _ => 16,
    };

    private static bool IsCut(object? value) => value switch
    {
        string text => text.EndsWith(TruncatedMarker, StringComparison.Ordinal),
        object?[] items => items.Any(IsCut),
        _ => false,
    };
}
