using System.Globalization;
using System.Text.RegularExpressions;

namespace DbDiagnostics.Core.Logs;

/// <summary>
/// Parses the time bounds accepted by the log tools: an ISO-8601 instant ("2026-05-01T10:00:00Z")
/// or a duration relative to now ("15m", "2h", "1d", "30s" — meaning that long ago).
/// </summary>
public static partial class TimeExpression
{
    public static DateTimeOffset? Parse(string? value, TimeProvider clock)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var relative = RelativeRegex().Match(value.Trim());
        if (relative.Success)
        {
            var amount = int.Parse(relative.Groups["n"].Value, CultureInfo.InvariantCulture);
            var span = relative.Groups["unit"].Value.ToLowerInvariant() switch
            {
                "s" => TimeSpan.FromSeconds(amount),
                "m" => TimeSpan.FromMinutes(amount),
                "h" => TimeSpan.FromHours(amount),
                _ => TimeSpan.FromDays(amount),
            };
            var now = clock.GetUtcNow();
            return span < now - DateTimeOffset.MinValue
                ? now - span
                : throw new DiagnosticsException($"'{value}' reaches before the earliest representable date.");
        }

        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant)
            ? instant
            : throw new DiagnosticsException($"Cannot read time '{value}'. Use ISO-8601 (2026-05-01T10:00:00Z) or a relative duration such as 15m, 2h or 1d.");
    }

    [GeneratedRegex(@"^(?<n>\d{1,6})\s*(?<unit>[smhd])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex RelativeRegex();
}
