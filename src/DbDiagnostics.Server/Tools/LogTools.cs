using System.ComponentModel;
using DbDiagnostics.Core.Logs;
using ModelContextProtocol.Server;

namespace DbDiagnostics.Server.Tools;

/// <summary>Read-only access to the application log directory.</summary>
[McpServerToolType]
public sealed class LogTools
{
    private const string TimeHelp = "ISO-8601 instant (2026-05-01T10:00:00Z) or a relative duration such as 15m, 2h or 1d.";
    private const string LevelHelp = "Minimum level: TRACE, DEBUG, INFO, WARN, ERROR or FATAL.";

    private readonly LogQueryService _logs;
    private readonly TimeProvider _clock;
    private readonly ToolExecution _execution;

    public LogTools(LogQueryService logs, TimeProvider clock, ToolExecution execution)
    {
        _logs = logs;
        _clock = clock;
        _execution = execution;
    }

    [McpServerTool(Name = "list_log_files", Title = "List log files", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Lists the log files available in the configured log directory, with size and last modification time.")]
    public IReadOnlyList<LogFileInfo> ListLogFiles() => _execution.Run(_logs.ListFiles);

    [McpServerTool(Name = "tail_log", Title = "Tail log", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Returns the last entries of a log file, optionally filtered. Multi-line entries such as stack traces are kept together. Sensitive values are masked.")]
    public LogQueryResult TailLog(
        [Description("File name relative to the log directory, as returned by list_log_files.")] string file,
        [Description("Number of entries to return (capped by the server limit). Default 50.")] int lines = 50,
        [Description("Optional case-insensitive regular expression the entry must match.")] string? pattern = null,
        [Description(LevelHelp)] string? minLevel = null,
        CancellationToken cancellationToken = default) =>
        _execution.Run(() => _logs.Tail(file, lines, new LogFilter(pattern, null, null, minLevel), cancellationToken));

    [McpServerTool(Name = "search_logs", Title = "Search logs", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Searches one log file, or all of them (in name order), by regular expression, time window and minimum level. Results are capped; 'truncated' tells when there were more matches and 'timedOut' when the time budget ran out. Sensitive values are masked before matching.")]
    public LogQueryResult SearchLogs(
        [Description("Case-insensitive regular expression to look for (e.g. \"timeout|deadlock\").")] string? pattern = null,
        [Description("File name relative to the log directory; all files are searched when omitted.")] string? file = null,
        [Description("Start of the time window. " + TimeHelp)] string? since = null,
        [Description("End of the time window. " + TimeHelp)] string? until = null,
        [Description(LevelHelp)] string? minLevel = null,
        [Description("Maximum number of entries to return (capped by the server limit).")] int limit = 100,
        CancellationToken cancellationToken = default) =>
        _execution.Run(() =>
        {
            var filter = new LogFilter(pattern, TimeExpression.Parse(since, _clock), TimeExpression.Parse(until, _clock), minLevel);
            return _logs.Search(file, filter, limit, cancellationToken);
        });
}
