using System.Text.RegularExpressions;

namespace DbDiagnostics.Core.Execution;

/// <summary>
/// Engine error messages quote the offending value (<c>invalid input syntax for type integer: "s3cr3t"</c>,
/// <c>value "123456789" is out of range</c>, <c>relation "a@b.c" does not exist</c>). Telling a value from
/// an identifier is not reliable, and a value may itself contain an unescaped quote, so everything from
/// an opening quote to the end of its line is masked.
/// </summary>
public static partial class DatabaseErrorText
{
    public static string Sanitize(string message) => QuotedText().Replace(message, "\"***\"");

    [GeneratedRegex(@"""[^\r\n]*", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex QuotedText();
}
