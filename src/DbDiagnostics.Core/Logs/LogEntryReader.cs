using System.Text;

namespace DbDiagnostics.Core.Logs;

/// <summary>
/// Streams a log file as <see cref="LogEntry"/> records. A line without its own timestamp that
/// follows a timestamped line is folded into that entry (stack traces, multi-line messages).
/// Files are opened with full sharing so logs that are being written can still be read.
/// </summary>
public sealed class LogEntryReader
{
    private readonly ILogLineParser _parser;
    private readonly int _maxLinesPerEntry;
    private readonly int _maxLineLength;

    public LogEntryReader(ILogLineParser parser, LogOptions options)
    {
        _parser = parser;
        _maxLinesPerEntry = Math.Max(1, options.MaxLinesPerEntry);
        _maxLineLength = Math.Max(256, options.MaxLineLength);
    }

    /// <param name="fullPath">File to read.</param>
    /// <param name="displayName">Name reported in each entry.</param>
    /// <param name="startOffset">Byte offset to start at. When it is past the start of the file, reading
    /// resumes at the first line that begins at or after it with a timestamp (so a window never starts
    /// with a fragment of a stack trace), and line numbers are unknown (null).</param>
    /// <param name="cancellationToken">Stops reading, even in the middle of a long line.</param>
    public IEnumerable<LogEntry> Read(string fullPath, string displayName, long startOffset = 0, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024,
            FileOptions.SequentialScan);

        // The encoding comes from the start of the file, also when reading from an offset.
        var (encoding, preambleLength) = DetectEncoding(stream);
        var unit = CodeUnitSize(encoding);
        var resumeAt = startOffset - (startOffset % unit) - unit;
        var fromStart = resumeAt <= preambleLength;
        stream.Seek(fromStart ? 0 : resumeAt, SeekOrigin.Begin);
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: fromStart);
        if (!fromStart)
        {
            // Skips the rest of the line that ends at the window's edge; it is empty when the window
            // starts exactly at a line start, because resumeAt is then that line's newline.
            ReadBoundedLine(reader, _maxLineLength, cancellationToken);
        }

        // Lines are skipped until one carries a timestamp — or, in a file without timestamps, until as
        // many lines as an entry may hold have gone by, so such files do not force a full read.
        var unsynchronisedLines = fromStart ? -1 : 0;
        PendingEntry? pending = null;
        long lineNumber = 0;
        while (ReadBoundedLine(reader, _maxLineLength, cancellationToken) is { } line && !cancellationToken.IsCancellationRequested)
        {
            lineNumber++;
            var parsed = _parser.Parse(line);
            if (unsynchronisedLines >= 0)
            {
                if (parsed.Timestamp is null && ++unsynchronisedLines <= _maxLinesPerEntry)
                {
                    continue;
                }

                unsynchronisedLines = -1;
            }
            if (pending is not null && parsed.Timestamp is null && pending.HasTimestamp)
            {
                pending.Append(line, _maxLinesPerEntry);
                continue;
            }

            if (pending is not null)
            {
                yield return pending.ToEntry(displayName);
            }

            pending = new PendingEntry(fromStart ? lineNumber : null, parsed, line);
        }

        if (pending is not null && !cancellationToken.IsCancellationRequested)
        {
            yield return pending.ToEntry(displayName);
        }
    }

    private static (Encoding Encoding, int PreambleLength) DetectEncoding(FileStream stream)
    {
        using (var probe = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true))
        {
            probe.Peek();
            stream.Seek(0, SeekOrigin.Begin);
            var encoding = probe.CurrentEncoding;
            var preamble = new byte[encoding.GetPreamble().Length];
            var hasPreamble = preamble.Length > 0 && stream.Read(preamble) == preamble.Length && preamble.SequenceEqual(encoding.GetPreamble());
            stream.Seek(0, SeekOrigin.Begin);
            return (encoding, hasPreamble ? preamble.Length : 0);
        }
    }

    private static int CodeUnitSize(Encoding encoding) => encoding switch
    {
        UnicodeEncoding => 2,
        UTF32Encoding => 4,
        _ => 1,
    };

    /// <summary>Reads one line but keeps at most <paramref name="maxLength"/> characters of it, so a
    /// single enormous line cannot exhaust memory.</summary>
    internal static string? ReadBoundedLine(TextReader reader, int maxLength, CancellationToken cancellationToken = default)
    {
        var c = reader.Read();
        if (c < 0)
        {
            return null;
        }

        var line = new StringBuilder();
        var clipped = false;
        for (long read = 1; c >= 0 && c != '\n'; read++)
        {
            if (line.Length < maxLength)
            {
                line.Append((char)c);
            }
            else if (c != '\r')
            {
                clipped = true;
            }

            if ((read & 0xFFFF) == 0 && cancellationToken.IsCancellationRequested)
            {
                break;
            }

            c = reader.Read();
        }

        if (line.Length > 0 && line[^1] == '\r')
        {
            line.Length--;
        }

        return clipped ? line.Append(" [... line truncated]").ToString() : line.ToString();
    }

    private sealed class PendingEntry
    {
        private readonly long? _lineNumber;
        private readonly ParsedLogLine _header;
        private readonly StringBuilder _message;
        private int _lines = 1;
        private bool _clipped;

        public PendingEntry(long? lineNumber, ParsedLogLine header, string firstLine)
        {
            _lineNumber = lineNumber;
            _header = header;
            _message = new StringBuilder(firstLine);
        }

        public bool HasTimestamp => _header.Timestamp is not null;

        public void Append(string line, int maxLines)
        {
            if (_lines >= maxLines)
            {
                _clipped = true;
                return;
            }

            _message.Append('\n').Append(line);
            _lines++;
        }

        public LogEntry ToEntry(string file)
        {
            var message = _clipped ? _message.Append("\n[... more lines omitted]").ToString() : _message.ToString();
            return new LogEntry(file, _lineNumber, _header.Timestamp, _header.Level, message);
        }
    }
}
