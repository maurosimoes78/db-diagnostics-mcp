using System.Text.RegularExpressions;

namespace DbDiagnostics.Core.Redaction;

/// <summary>Masks sensitive values inside free text (log lines, plan filters, string cells).</summary>
public interface ITextRedactor
{
    string Redact(string text);
}

/// <summary>Decides whether a column holds sensitive data and must be masked as a whole.</summary>
public interface ISensitiveColumnPolicy
{
    bool IsSensitive(string columnName);
}

/// <summary>One masking strategy applied by <see cref="CompositeTextRedactor"/> (Strategy).</summary>
public interface IRedactionRule
{
    string Apply(string text);
}

public sealed class RedactionOptions
{
    public const string Mask = "***";

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Regular expressions matched (case-insensitively) against result column names. This is
    /// best-effort: an alias or an expression (<c>password AS h</c>, <c>upper(password)</c>) hides the
    /// name, so column privileges on the database login remain the real control.
    /// </summary>
    public List<string> SensitiveColumnPatterns { get; set; } =
    [
        "pass(word|wd)?", "pwd", "secret", "token", "api_?key", "private_?key", "salt", "hash",
        "ssn", "social_?security", "tax_?id", "cpf", "credit_?card", "card_?number", "cvv", "iban",
    ];

    /// <summary>Extra regular expressions whose matches are replaced by the mask in any text.</summary>
    public List<string> AdditionalValuePatterns { get; set; } = [];
}

public sealed class RegexRedactionRule : IRedactionRule
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);
    private readonly Regex _regex;
    private readonly string _replacement;

    public RegexRedactionRule(string pattern, string replacement)
    {
        _regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
        _replacement = replacement;
    }

    public string Apply(string text) => _regex.Replace(text, _replacement);
}

/// <summary>Masks digit runs that look like payment card numbers and pass the Luhn checksum.</summary>
public sealed class CardNumberRedactionRule : IRedactionRule
{
    private static readonly Regex Candidate = new(
        @"\b\d(?:[ -]?\d){12,18}\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public string Apply(string text) =>
        Candidate.Replace(text, m => PassesLuhn(m.Value) ? RedactionOptions.Mask : m.Value);

    internal static bool PassesLuhn(string value)
    {
        var digits = value.Where(char.IsAsciiDigit).Select(c => c - '0').ToArray();
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i];
            if (i % 2 == 1)
            {
                d *= 2;
                if (d > 9)
                {
                    d -= 9;
                }
            }

            sum += d;
        }

        return digits.Length >= 13 && sum % 10 == 0;
    }
}

/// <summary>Applies every rule strategy in sequence.</summary>
public sealed class CompositeTextRedactor : ITextRedactor
{
    private readonly IReadOnlyList<IRedactionRule> _rules;

    public CompositeTextRedactor(IEnumerable<IRedactionRule> rules) => _rules = rules.ToArray();

    public string Redact(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        foreach (var rule in _rules)
        {
            text = rule.Apply(text);
        }

        return text;
    }
}

/// <summary>Null Object used when redaction is switched off.</summary>
public sealed class NullTextRedactor : ITextRedactor
{
    public static readonly NullTextRedactor Instance = new();

    public string Redact(string text) => text;
}

/// <summary>Null Object used when redaction is switched off.</summary>
public sealed class NoSensitiveColumns : ISensitiveColumnPolicy
{
    public static readonly NoSensitiveColumns Instance = new();

    public bool IsSensitive(string columnName) => false;
}

public sealed class PatternSensitiveColumnPolicy : ISensitiveColumnPolicy
{
    private readonly Regex[] _patterns;

    public PatternSensitiveColumnPolicy(IEnumerable<string> patterns) =>
        _patterns = patterns
            .Select(p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            .ToArray();

    public bool IsSensitive(string columnName) => _patterns.Any(p => p.IsMatch(columnName));
}

/// <summary>Builds the redaction components from options (static factory).</summary>
public static class RedactionFactory
{
    public static ITextRedactor CreateTextRedactor(RedactionOptions options)
    {
        if (!options.Enabled)
        {
            return NullTextRedactor.Instance;
        }

        var mask = RedactionOptions.Mask;
        var rules = new List<IRedactionRule>
        {
            // Credentials embedded in URLs: scheme://user:password@host
            new RegexRedactionRule(@"(?<=://)[^/\s:@]+:[^/\s@]+(?=@)", $"{mask}:{mask}"),

            // key=value / key: value pairs, as found in connection strings, query strings, logs and JSON ("key": "value").
            new RegexRedactionRule(
                @"\b([a-z0-9_]*(?:password|passwd|pwd|secret|api[_-]?key|token)[a-z0-9_]*)([""']?\s*[=:]\s*)(""[^""]*""|'[^']*'|[^\s;,&}]+)",
                $"$1$2{mask}"),
            new RegexRedactionRule(@"\bbearer\s+[a-z0-9\-._~+/]+=*", $"Bearer {mask}"),
            new RegexRedactionRule(@"\beyJ[a-z0-9_-]+\.[a-z0-9_-]+\.[a-z0-9_-]+", mask),
            new RegexRedactionRule(@"[a-z0-9._%+-]+@[a-z0-9.-]+\.[a-z]{2,}", $"{mask}@{mask}"),
            new CardNumberRedactionRule(),
        };
        rules.AddRange(options.AdditionalValuePatterns.Select(p => new RegexRedactionRule(p, mask)));
        return new CompositeTextRedactor(rules);
    }

    public static ISensitiveColumnPolicy CreateColumnPolicy(RedactionOptions options) =>
        options.Enabled
            ? new PatternSensitiveColumnPolicy(options.SensitiveColumnPatterns)
            : NoSensitiveColumns.Instance;
}
