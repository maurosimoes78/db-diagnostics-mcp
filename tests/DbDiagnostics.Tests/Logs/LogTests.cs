using DbDiagnostics.Core;
using DbDiagnostics.Core.Logs;
using DbDiagnostics.Core.Redaction;
using DbDiagnostics.Tests.Support;

namespace DbDiagnostics.Tests.Logs;

public sealed class LogLineParserTests
{
    private readonly DefaultLogLineParser _parser = new();

    [Theory]
    [InlineData("2025-03-10 08:00:01.120 INFO  [web] started", "2025-03-10T08:00:01.120Z", "INFO")]
    [InlineData("2025-03-10T08:00:01Z [WRN] disk almost full", "2025-03-10T08:00:01Z", "WARN")]
    [InlineData("[2025-03-10 08:00:01,500] ERROR boom", "2025-03-10T08:00:01.500Z", "ERROR")]
    [InlineData("2025-03-10T10:00:01+02:00 level=error msg=x", "2025-03-10T08:00:01Z", "ERROR")]
    [InlineData("{\"@t\":\"2025-03-10T08:30:01Z\",\"@l\":\"Error\",\"@m\":\"x\"}", "2025-03-10T08:30:01Z", "ERROR")]
    [InlineData("{\"timestamp\":\"2025-03-10T08:30:01Z\",\"level\":\"warning\"}", "2025-03-10T08:30:01Z", "WARN")]
    public void Reads_timestamp_and_level(string line, string expectedTimestamp, string expectedLevel)
    {
        var parsed = _parser.Parse(line);

        Assert.Equal(DateTimeOffset.Parse(expectedTimestamp, System.Globalization.CultureInfo.InvariantCulture), parsed.Timestamp);
        Assert.Equal(expectedLevel, parsed.Level);
    }

    [Theory]
    [InlineData("   at Shop.Data.Repo.Find() in Repo.cs:line 88")]
    [InlineData("plain text without a timestamp")]
    public void Lines_without_timestamp_have_none(string line) =>
        Assert.Null(_parser.Parse(line).Timestamp);

    [Fact]
    public void Does_not_take_level_names_inside_words()
    {
        Assert.Null(_parser.Parse("2025-03-10 08:00:01 Informational banner").Level);
    }
}

public sealed class LogQueryServiceTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    private LogQueryService CreateService(string? directory = null, int maxResults = 200)
    {
        var options = new LogOptions { Directory = directory ?? TestPaths.SampleLogs, MaxResults = maxResults };
        return new LogQueryService(
            new LogFileCatalog(options),
            new LogEntryReader(new DefaultLogLineParser(), options),
            RedactionFactory.CreateTextRedactor(new RedactionOptions()),
            options);
    }

    [Fact]
    public void Lists_files_relative_to_the_root()
    {
        var files = CreateService().ListFiles();

        Assert.Equal(["app.log", "scheduler.log"], files.Select(f => f.Name));
        Assert.All(files, f => Assert.True(f.SizeBytes > 0));
    }

    [Fact]
    public void Tail_returns_last_entries_and_folds_stack_traces()
    {
        var result = CreateService().Tail("app.log", 5, LogFilter.None);

        Assert.Equal(5, result.Entries.Count);
        Assert.True(result.Truncated);
        Assert.Equal("FATAL", result.Entries[^1].Level);
        var error = CreateService().Search("app.log", new LogFilter("statement timeout", null, null, "ERROR"), 10).Entries.Single();
        Assert.Contains("OrderRepository.FindPendingAsync", error.Message, StringComparison.Ordinal);
        Assert.Equal(7L, error.LineNumber);
    }

    [Fact]
    public void Search_filters_by_level_across_all_files()
    {
        var result = CreateService().Search(null, new LogFilter(null, null, null, "ERROR"), 50);

        Assert.Equal(2, result.FilesScanned);
        Assert.Equal(4, result.Entries.Count);
        Assert.All(result.Entries, e => Assert.Contains(e.Level, new[] { "ERROR", "FATAL" }));
    }

    [Fact]
    public void Search_filters_by_time_window()
    {
        var since = DateTimeOffset.Parse("2025-03-10T08:29:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var until = DateTimeOffset.Parse("2025-03-10T08:31:00Z", System.Globalization.CultureInfo.InvariantCulture);

        var result = CreateService().Search(null, new LogFilter(null, since, until, null), 50);

        Assert.Equal(4, result.Entries.Count);
        Assert.All(result.Entries, e => Assert.InRange(e.Timestamp!.Value, since, until));
    }

    [Fact]
    public void Search_stops_at_the_limit_and_flags_truncation()
    {
        var result = CreateService().Search("app.log", LogFilter.None, 3);

        Assert.Equal(3, result.Entries.Count);
        Assert.True(result.Truncated);
    }

    [Fact]
    public void Results_are_redacted()
    {
        var messages = string.Join("\n", CreateService().Search("app.log", LogFilter.None, 100).Entries.Select(e => e.Message));

        Assert.DoesNotContain("customer42@example.com", messages, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t-value", messages, StringComparison.Ordinal);
        Assert.DoesNotContain("4111 1111 1111 1111", messages, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", messages, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../secrets.log")]
    [InlineData("sub/../../secrets.log")]
    public void Refuses_paths_outside_the_root(string name)
    {
        _directory.Write("logs/app.log", "2025-01-01 00:00:00 INFO ok");
        _directory.Write("secrets.log", "2025-01-01 00:00:00 INFO secret");

        var service = CreateService(Path.Combine(_directory.Path, "logs"));

        Assert.Throws<DiagnosticsException>(() => service.Tail(name, 10, LogFilter.None));
    }

    [Fact]
    public void Masked_values_cannot_be_probed_with_a_search_pattern()
    {
        var service = CreateService();

        Assert.Empty(service.Search("app.log", new LogFilter("s3cr3t", null, null, null), 10).Entries);
        Assert.Empty(service.Search("app.log", new LogFilter("customer42@", null, null, null), 10).Entries);
        Assert.Single(service.Search("app.log", new LogFilter(@"Password=\*\*\*", null, null, null), 10).Entries);
    }

    [Fact]
    public void Refuses_links_to_directories_outside_the_root()
    {
        var outside = Path.Combine(_directory.Path, "outside");
        _directory.Write("outside/secret.log", "2025-01-01 00:00:00 INFO secret");
        _directory.Write("logs/app.log", "2025-01-01 00:00:00 INFO ok");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_directory.Path, "logs", "link"), outside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // Creating links needs a privilege this environment does not grant.
        }

        var service = CreateService(Path.Combine(_directory.Path, "logs"));

        Assert.Throws<DiagnosticsException>(() => service.Tail("link/secret.log", 10, LogFilter.None));
        Assert.DoesNotContain(service.ListFiles(), f => f.Name.StartsWith("link", StringComparison.Ordinal));
    }

    [Fact]
    public void Tail_of_a_large_file_reads_only_its_end()
    {
        var lines = Enumerable.Range(0, 20_000).Select(i => $"2025-01-01 00:00:00 {(i % 1000 == 0 ? "ERROR" : "INFO")} event {i}");
        _directory.Write("big.log", string.Join('\n', lines));
        var options = new LogOptions { Directory = _directory.Path, TailWindowBytes = 8192 };
        var service = new LogQueryService(new LogFileCatalog(options), new LogEntryReader(new DefaultLogLineParser(), options), NullTextRedactor.Instance, options);

        var last = service.Tail("big.log", 3, LogFilter.None);
        Assert.Equal(["event 19997", "event 19998", "event 19999"], last.Entries.Select(e => e.Message[^11..]));
        Assert.True(last.Truncated);
        Assert.All(last.Entries, e => Assert.Null(e.LineNumber));

        // Sparse matches force the window to widen until enough are found.
        var errors = service.Tail("big.log", 5, new LogFilter(null, null, null, "ERROR"));
        Assert.Equal(["event 15000", "event 16000", "event 17000", "event 18000", "event 19000"], errors.Entries.Select(e => e.Message[^11..]));
        Assert.False(errors.TimedOut);

        var all = service.Tail("big.log", 50, new LogFilter("event 1234$", null, null, null));
        Assert.Equal(1235L, Assert.Single(all.Entries).LineNumber);
    }

    [Fact]
    public void Tail_window_never_starts_with_a_stack_trace_fragment()
    {
        var text = string.Join('\n', Enumerable.Range(0, 400).Select(i =>
            $"2025-01-01 00:00:00 ERROR failure {i}\n   at Frame.A()\n   at Frame.B()\n   at Frame.C()"));
        _directory.Write("traces.log", text);
        var options = new LogOptions { Directory = _directory.Path, TailWindowBytes = 4096 };
        var service = new LogQueryService(new LogFileCatalog(options), new LogEntryReader(new DefaultLogLineParser(), options), NullTextRedactor.Instance, options);

        var result = service.Tail("traces.log", 20, LogFilter.None);

        Assert.Equal(20, result.Entries.Count);
        Assert.All(result.Entries, e => Assert.Equal("ERROR", e.Level));
        Assert.EndsWith("failure 399\n   at Frame.A()\n   at Frame.B()\n   at Frame.C()", result.Entries[^1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Tail_of_a_large_utf16_file_is_decoded_and_redacted()
    {
        var lines = Enumerable.Range(0, 3000).Select(i => $"2025-01-01 00:00:00 INFO connect Password=hunter{i} ok");
        File.WriteAllText(Path.Combine(_directory.Path, "utf16.log"), string.Join("\r\n", lines), System.Text.Encoding.Unicode);
        var options = new LogOptions { Directory = _directory.Path, TailWindowBytes = 4097 };
        var service = new LogQueryService(new LogFileCatalog(options), new LogEntryReader(new DefaultLogLineParser(), options), RedactionFactory.CreateTextRedactor(new RedactionOptions()), options);

        var entries = service.Tail("utf16.log", 3, LogFilter.None).Entries;

        Assert.Equal(3, entries.Count);
        Assert.All(entries, e => Assert.Equal("2025-01-01 00:00:00 INFO connect Password=*** ok", e.Message));
    }

    [Fact]
    public void Search_skips_files_that_disappear()
    {
        _directory.Write("a.log", "2025-01-01 00:00:00 INFO one");
        var options = new LogOptions { Directory = _directory.Path };
        var catalog = new LogFileCatalog(options);
        var service = new LogQueryService(catalog, new LogEntryReader(new DefaultLogLineParser(), options), NullTextRedactor.Instance, options);
        _directory.Write("b.log", "2025-01-01 00:00:00 INFO two");

        File.Delete(Path.Combine(_directory.Path, "a.log"));

        Assert.Equal("2025-01-01 00:00:00 INFO two", Assert.Single(service.Search(null, LogFilter.None, 10).Entries).Message);
    }

    [Fact]
    public void Unreadable_files_fail_alone_with_a_clear_message()
    {
        _directory.Write("a.log", "2025-01-01 00:00:00 INFO one");
        var locked = _directory.Write("b.log", "2025-01-01 00:00:00 INFO two");
        var options = new LogOptions { Directory = _directory.Path };
        var service = new LogQueryService(new LogFileCatalog(options), new LogEntryReader(new DefaultLogLineParser(), options), NullTextRedactor.Instance, options);

        // An exclusive handle makes the file unreadable on Windows; elsewhere the test still checks the happy path.
        using (OperatingSystem.IsWindows() ? new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null)
        {
            var found = service.Search(null, LogFilter.None, 10).Entries;
            Assert.Contains(found, e => e.Message.EndsWith("one", StringComparison.Ordinal));

            if (OperatingSystem.IsWindows())
            {
                var ex = Assert.Throws<LogFileUnavailableException>(() => service.Tail("b.log", 5, LogFilter.None));
                Assert.DoesNotContain(_directory.Path, ex.Message, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void Cancellation_is_honoured()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() => CreateService().Search(null, LogFilter.None, 10, cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => CreateService().Tail("app.log", 10, LogFilter.None, cancelled.Token));
    }

    [Fact]
    public void Oversized_lines_are_clipped()
    {
        _directory.Write("huge.log", "2025-01-01 00:00:00 INFO " + new string('x', 100_000) + "\n2025-01-01 00:00:01 INFO next");
        var options = new LogOptions { Directory = _directory.Path, MaxLineLength = 1000 };
        var service = new LogQueryService(new LogFileCatalog(options), new LogEntryReader(new DefaultLogLineParser(), options), NullTextRedactor.Instance, options);

        var entries = service.Search("huge.log", LogFilter.None, 10).Entries;

        Assert.Equal(2, entries.Count);
        Assert.True(entries[0].Message.Length < 1100);
        Assert.EndsWith("[... line truncated]", entries[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_absolute_paths_and_unlisted_extensions()
    {
        var log = _directory.Write("app.log", "2025-01-01 00:00:00 INFO ok");
        _directory.Write("data.bin", "binary");
        var service = CreateService(_directory.Path);

        Assert.Throws<DiagnosticsException>(() => service.Tail(log, 10, LogFilter.None));
        Assert.Throws<DiagnosticsException>(() => service.Tail("data.bin", 10, LogFilter.None));
    }

    [Fact]
    public void Reports_missing_configuration_and_bad_input()
    {
        var unconfigured = new LogQueryService(
            new LogFileCatalog(new LogOptions()),
            new LogEntryReader(new DefaultLogLineParser(), new LogOptions()),
            NullTextRedactor.Instance,
            new LogOptions());

        Assert.Throws<DiagnosticsException>(() => unconfigured.ListFiles());
        Assert.Throws<DiagnosticsException>(() => CreateService().Search(null, new LogFilter("(unclosed", null, null, null), 10));
        Assert.Throws<DiagnosticsException>(() => CreateService().Search(null, new LogFilter(null, null, null, "LOUD"), 10));
    }

    [Fact]
    public void Clips_very_long_entries()
    {
        var lines = string.Join('\n', Enumerable.Range(0, 100).Select(i => $"   at Frame{i}()"));
        _directory.Write("big.log", "2025-01-01 00:00:00 ERROR crash\n" + lines + "\n2025-01-01 00:00:01 INFO next");
        var options = new LogOptions { Directory = _directory.Path, MaxLinesPerEntry = 10 };
        var service = new LogQueryService(new LogFileCatalog(options), new LogEntryReader(new DefaultLogLineParser(), options), NullTextRedactor.Instance, options);

        var entries = service.Search("big.log", LogFilter.None, 10).Entries;

        Assert.Equal(2, entries.Count);
        Assert.Equal(11, entries[0].Message.Split('\n').Length);
        Assert.EndsWith("[... more lines omitted]", entries[0].Message, StringComparison.Ordinal);
    }
}

public sealed class TimeExpressionTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static readonly DateTimeOffset Now = new(2025, 3, 10, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("30s", 0, 0, 30)]
    [InlineData("15m", 0, 15, 0)]
    [InlineData("2h", 2, 0, 0)]
    [InlineData("1d", 24, 0, 0)]
    public void Parses_relative_durations(string value, int hours, int minutes, int seconds) =>
        Assert.Equal(Now - new TimeSpan(hours, minutes, seconds), TimeExpression.Parse(value, new FixedClock(Now)));

    [Fact]
    public void Parses_absolute_instants_as_utc()
    {
        Assert.Equal(new DateTimeOffset(2025, 3, 10, 8, 0, 0, TimeSpan.Zero), TimeExpression.Parse("2025-03-10T08:00:00Z", TimeProvider.System));
        Assert.Equal(new DateTimeOffset(2025, 3, 10, 8, 0, 0, TimeSpan.Zero), TimeExpression.Parse("2025-03-10 08:00:00", TimeProvider.System));
    }

    [Fact]
    public void Empty_is_no_bound_and_garbage_is_an_error()
    {
        Assert.Null(TimeExpression.Parse(" ", TimeProvider.System));
        Assert.Throws<DiagnosticsException>(() => TimeExpression.Parse("999999d", TimeProvider.System));
        Assert.Throws<DiagnosticsException>(() => TimeExpression.Parse("yesterday-ish", TimeProvider.System));
    }
}
