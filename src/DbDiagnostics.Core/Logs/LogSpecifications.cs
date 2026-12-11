using System.Text.RegularExpressions;

namespace DbDiagnostics.Core.Logs;

/// <summary>
/// A filter over log entries (Specification). Filters are combined with <see cref="AllOfSpecification"/>
/// (Composite), so each query is built from small, independently testable predicates.
/// </summary>
public interface ILogSpecification
{
    bool IsSatisfiedBy(LogEntry entry);
}

public sealed class AllOfSpecification : ILogSpecification
{
    private readonly IReadOnlyList<ILogSpecification> _parts;

    public AllOfSpecification(IEnumerable<ILogSpecification> parts) => _parts = parts.ToArray();

    public bool IsSatisfiedBy(LogEntry entry) => _parts.All(p => p.IsSatisfiedBy(entry));
}

public sealed class PatternSpecification : ILogSpecification
{
    private readonly Regex _regex;

    public PatternSpecification(string pattern)
    {
        try
        {
            _regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException ex)
        {
            throw new DiagnosticsException($"Invalid regular expression: {ex.Message}", ex);
        }
    }

    public bool IsSatisfiedBy(LogEntry entry)
    {
        try
        {
            return _regex.IsMatch(entry.Message);
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new DiagnosticsException("The search pattern took too long to evaluate; simplify it.", ex);
        }
    }
}

/// <summary>Keeps entries inside [since, until]; entries without a timestamp never match a window.</summary>
public sealed class TimeWindowSpecification : ILogSpecification
{
    private readonly DateTimeOffset? _since;
    private readonly DateTimeOffset? _until;

    public TimeWindowSpecification(DateTimeOffset? since, DateTimeOffset? until)
    {
        if (since > until)
        {
            throw new DiagnosticsException("'since' must not be later than 'until'.");
        }

        _since = since;
        _until = until;
    }

    public bool IsSatisfiedBy(LogEntry entry) =>
        entry.Timestamp is { } ts && (_since is null || ts >= _since) && (_until is null || ts <= _until);
}

/// <summary>Keeps entries at or above a level; entries whose level is unknown never match.</summary>
public sealed class MinimumLevelSpecification : ILogSpecification
{
    private readonly int _minimum;

    public MinimumLevelSpecification(string level) =>
        _minimum = LogLevels.Rank(level)
            ?? throw new DiagnosticsException($"Unknown log level '{level}'. Use TRACE, DEBUG, INFO, WARN, ERROR or FATAL.");

    public bool IsSatisfiedBy(LogEntry entry) => LogLevels.Rank(entry.Level) >= _minimum;
}

public sealed record LogFilter(string? Pattern, DateTimeOffset? Since, DateTimeOffset? Until, string? MinimumLevel)
{
    public static readonly LogFilter None = new(null, null, null, null);

    public ILogSpecification ToSpecification()
    {
        var parts = new List<ILogSpecification>();
        if (!string.IsNullOrEmpty(Pattern))
        {
            parts.Add(new PatternSpecification(Pattern));
        }

        if (Since is not null || Until is not null)
        {
            parts.Add(new TimeWindowSpecification(Since, Until));
        }

        if (!string.IsNullOrEmpty(MinimumLevel))
        {
            parts.Add(new MinimumLevelSpecification(MinimumLevel));
        }

        return new AllOfSpecification(parts);
    }
}
