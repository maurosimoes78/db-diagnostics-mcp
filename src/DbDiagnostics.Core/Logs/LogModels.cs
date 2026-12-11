namespace DbDiagnostics.Core.Logs;

public sealed class LogOptions
{
    /// <summary>Root directory that holds the application logs. Log tools are disabled when empty.</summary>
    public string? Directory { get; set; }

    /// <summary>File name patterns (searched recursively below <see cref="Directory"/>).</summary>
    public List<string> FilePatterns { get; set; } = ["*.log", "*.txt", "*.json", "*.log.*"];

    public int MaxResults { get; set; } = 200;

    /// <summary>Lines merged into one entry at most (stack traces following a timestamped line).</summary>
    public int MaxLinesPerEntry { get; set; } = 50;

    /// <summary>Characters kept per physical line; the rest of an oversized line is skipped.</summary>
    public int MaxLineLength { get; set; } = 16 * 1024;

    /// <summary>Time budget of one tail or search; partial results are returned when it runs out.</summary>
    public int QueryTimeoutSeconds { get; set; } = 30;

    /// <summary>How much of the end of a file tail_log reads first; it widens until enough entries are found.</summary>
    public int TailWindowBytes { get; set; } = 256 * 1024;
}

/// <summary>A listed log file could not be opened or read (rotated away, locked, no permission).</summary>
public sealed class LogFileUnavailableException : DiagnosticsException
{
    public LogFileUnavailableException(string name, Exception innerException)
        : base($"Log file '{name}' could not be read (it may have been rotated away, be locked or be unreadable).", innerException)
    {
    }
}

public sealed record LogFileInfo(string Name, long SizeBytes, DateTimeOffset LastModifiedUtc);

/// <summary>
/// One logical log record; continuation lines (e.g. stack traces) are folded into it. The line
/// number is null when the file was read from an offset (tail of a large file).
/// </summary>
public sealed record LogEntry(string File, long? LineNumber, DateTimeOffset? Timestamp, string? Level, string Message);

/// <param name="Entries">Matching entries, redacted.</param>
/// <param name="FilesScanned">Number of files opened.</param>
/// <param name="Truncated">More entries matched than were returned.</param>
/// <param name="TimedOut">The query hit the time budget; the entries found so far are returned.</param>
public sealed record LogQueryResult(IReadOnlyList<LogEntry> Entries, int FilesScanned, bool Truncated, bool TimedOut);

/// <summary>Canonical log levels and the aliases used by common logging libraries.</summary>
public static class LogLevels
{
    private static readonly Dictionary<string, (string Name, int Rank)> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TRACE"] = ("TRACE", 0), ["VERBOSE"] = ("TRACE", 0), ["VRB"] = ("TRACE", 0), ["TRC"] = ("TRACE", 0),
        ["DEBUG"] = ("DEBUG", 1), ["DBG"] = ("DEBUG", 1), ["DBUG"] = ("DEBUG", 1),
        ["INFO"] = ("INFO", 2), ["INFORMATION"] = ("INFO", 2), ["INF"] = ("INFO", 2), ["NOTICE"] = ("INFO", 2),
        ["WARN"] = ("WARN", 3), ["WARNING"] = ("WARN", 3), ["WRN"] = ("WARN", 3),
        ["ERROR"] = ("ERROR", 4), ["ERR"] = ("ERROR", 4), ["FAIL"] = ("ERROR", 4),
        ["FATAL"] = ("FATAL", 5), ["CRITICAL"] = ("FATAL", 5), ["CRIT"] = ("FATAL", 5), ["FTL"] = ("FATAL", 5),
        ["PANIC"] = ("FATAL", 5), ["EMERG"] = ("FATAL", 5), ["ALERT"] = ("FATAL", 5),
    };

    public static IEnumerable<string> AllAliases => Aliases.Keys;

    public static string? Normalize(string? level) =>
        level is not null && Aliases.TryGetValue(level, out var entry) ? entry.Name : null;

    public static int? Rank(string? level) =>
        level is not null && Aliases.TryGetValue(level, out var entry) ? entry.Rank : null;
}
