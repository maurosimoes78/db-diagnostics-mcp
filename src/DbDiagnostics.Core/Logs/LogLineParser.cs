using System.Globalization;
using System.Text.RegularExpressions;

namespace DbDiagnostics.Core.Logs;

public sealed record ParsedLogLine(DateTimeOffset? Timestamp, string? Level);

/// <summary>Extracts the timestamp and level of a raw log line (Strategy: swap for custom formats).</summary>
public interface ILogLineParser
{
    ParsedLogLine Parse(string line);
}

/// <summary>
/// Recognises the formats produced by most logging libraries: an ISO-8601-like timestamp at the
/// start of the line (optionally bracketed, with 'T' or space, optional fraction and offset) and a
/// level token in the first part of the line ("INFO", "[WRN]", "level=error", "&lt;error&gt;").
/// JSON lines with "timestamp"/"@t"/"time" and "level"/"@l" properties are recognised too.
/// Timestamps without an offset are taken as UTC.
/// </summary>
public sealed partial class DefaultLogLineParser : ILogLineParser
{
    private const int LevelSearchWindow = 80;

    private static readonly string[] TimestampFormats =
    [
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd HH:mm:ss.FFFFFFFK", "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", "yyyy-MM-dd HH:mm:ss zzz",
    ];

    private static readonly Regex LevelRegex = new(
        @"(?<![A-Za-z])(?:level[""']?\s*[=:]\s*[""']?)?(" + string.Join("|", LogLevels.AllAliases.OrderByDescending(a => a.Length)) + @")(?![A-Za-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    public ParsedLogLine Parse(string line)
    {
        if (line.StartsWith('{'))
        {
            return ParseJson(line);
        }

        var timestamp = LeadingTimestamp().Match(line);
        var level = FindLevel(line, timestamp.Success ? timestamp.Index + timestamp.Length : 0);
        return new ParsedLogLine(timestamp.Success ? ParseTimestamp(timestamp.Groups["ts"].Value) : null, level);
    }

    private static string? FindLevel(string line, int start)
    {
        var length = Math.Min(LevelSearchWindow, line.Length - start);
        if (length <= 0)
        {
            return null;
        }

        var match = LevelRegex.Match(line, start, length);
        return match.Success ? LogLevels.Normalize(match.Groups[1].Value) : null;
    }

    private static ParsedLogLine ParseJson(string line)
    {
        var ts = JsonTimestamp().Match(line);
        var level = JsonLevel().Match(line);
        return new ParsedLogLine(
            ts.Success ? ParseTimestamp(ts.Groups["v"].Value) : null,
            level.Success ? LogLevels.Normalize(level.Groups["v"].Value) : null);
    }

    internal static DateTimeOffset? ParseTimestamp(string value)
    {
        var normalized = value.Replace(',', '.');
        return DateTimeOffset.TryParseExact(
            normalized,
            TimestampFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out parsed)
                ? parsed.ToUniversalTime()
                : null;
    }

    [GeneratedRegex(@"^\[?(?<ts>\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:[.,]\d{1,9})?(?:\s?(?:Z|[+-]\d{2}:?\d{2}))?)\]?", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex LeadingTimestamp();

    [GeneratedRegex(@"""(?:@t|timestamp|time|ts|@timestamp)""\s*:\s*""(?<v>[^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex JsonTimestamp();

    [GeneratedRegex(@"""(?:@l|level|severity|lvl)""\s*:\s*""(?<v>[^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex JsonLevel();
}
