using DbDiagnostics.Core.Redaction;

namespace DbDiagnostics.Core.Logs;

/// <summary>
/// Facade over the log catalog, reader, filters and redaction used by the log tools. Entries are
/// redacted before they are filtered, so a search pattern can never be used to probe a masked value,
/// and every query runs under <see cref="LogOptions.QueryTimeoutSeconds"/>.
/// </summary>
public sealed class LogQueryService
{
    private readonly LogFileCatalog _catalog;
    private readonly LogEntryReader _reader;
    private readonly ITextRedactor _redactor;
    private readonly LogOptions _options;

    public LogQueryService(LogFileCatalog catalog, LogEntryReader reader, ITextRedactor redactor, LogOptions options)
    {
        _catalog = catalog;
        _reader = reader;
        _redactor = redactor;
        _options = options;
    }

    public IReadOnlyList<LogFileInfo> ListFiles() => _catalog.ListFiles();

    /// <summary>
    /// The last <paramref name="count"/> entries of a file that satisfy the filter. Only the end of the
    /// file is read at first; the window grows until enough entries are found or the start is reached.
    /// </summary>
    public LogQueryResult Tail(string file, int count, LogFilter filter, CancellationToken cancellationToken = default)
    {
        var limit = ClampLimit(count);
        var specification = filter.ToSpecification();
        var path = _catalog.Resolve(file);
        long size;
        try
        {
            size = new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LogFileUnavailableException(file, ex);
        }

        using var deadline = Deadline(cancellationToken);
        for (long window = Math.Max(4096, _options.TailWindowBytes); ; window *= 4)
        {
            var start = Math.Max(0, size - window);
            var entries = new Queue<LogEntry>(limit);
            var dropped = false;
            var completed = Scan(path, start, specification, entry =>
            {
                if (entries.Count == limit)
                {
                    entries.Dequeue();
                    dropped = true;
                }

                entries.Enqueue(entry);
                return true;
            }, deadline.Token);

            if (!completed)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (!completed || entries.Count == limit || start == 0)
            {
                // Entries before the window may also match, so a full window counts as truncated.
                return new LogQueryResult(entries.ToArray(), 1, dropped || (start > 0 && entries.Count == limit), !completed);
            }
        }
    }

    /// <summary>
    /// Entries matching the filter in one file, or in every log file (in name order),
    /// stopping after <paramref name="limit"/> matches.
    /// </summary>
    public LogQueryResult Search(string? file, LogFilter filter, int limit, CancellationToken cancellationToken = default)
    {
        var max = ClampLimit(limit);
        var specification = filter.ToSpecification();
        var listed = _catalog.ListFiles();
        var singleFile = !string.IsNullOrWhiteSpace(file);
        var paths = singleFile ? [_catalog.Resolve(file!, listed)] : listed.Select(f => f.Name).ToArray();

        var results = new List<LogEntry>();
        var scanned = 0;
        var truncated = false;
        using var deadline = Deadline(cancellationToken);
        foreach (var candidate in paths)
        {
            // A file rotated away after the listing is skipped instead of failing the whole search.
            if (!TryResolve(candidate, singleFile, listed, out var path))
            {
                continue;
            }

            scanned++;
            bool completed;
            try
            {
                completed = Scan(path, 0, specification, entry =>
                {
                    if (results.Count == max)
                    {
                        truncated = true;
                        return false;
                    }

                    results.Add(entry);
                    return true;
                }, deadline.Token);
            }
            catch (LogFileUnavailableException) when (!singleFile)
            {
                continue;
            }

            if (truncated)
            {
                break;
            }

            if (!completed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new LogQueryResult(results, scanned, Truncated: true, TimedOut: true);
            }
        }

        return new LogQueryResult(results, scanned, truncated, TimedOut: false);
    }

    /// <summary>
    /// Feeds redacted, matching entries to <paramref name="accept"/> until it returns false or the
    /// file ends. Returns false only when the deadline expired first.
    /// </summary>
    private bool Scan(string path, long startOffset, ILogSpecification specification, Func<LogEntry, bool> accept, CancellationToken deadline)
    {
        var name = _catalog.ToRelativeName(path);
        try
        {
            foreach (var raw in _reader.Read(path, name, startOffset, deadline))
            {
                var entry = raw with { Message = _redactor.Redact(raw.Message) };
                if (specification.IsSatisfiedBy(entry) && !accept(entry))
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The OS message would reveal the server's file system layout, so it is not passed on.
            throw new LogFileUnavailableException(name, ex);
        }

        return !deadline.IsCancellationRequested;
    }

    private bool TryResolve(string candidate, bool alreadyResolved, IReadOnlyList<LogFileInfo> listed, out string path)
    {
        if (alreadyResolved)
        {
            path = candidate;
            return true;
        }

        try
        {
            path = _catalog.Resolve(candidate, listed);
            return true;
        }
        catch (DiagnosticsException)
        {
            path = string.Empty;
            return false;
        }
    }

    private CancellationTokenSource Deadline(CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.QueryTimeoutSeconds)));
        return source;
    }

    private int ClampLimit(int requested) =>
        Math.Clamp(requested <= 0 ? _options.MaxResults : requested, 1, Math.Max(1, _options.MaxResults));
}
