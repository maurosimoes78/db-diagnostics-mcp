namespace DbDiagnostics.Core.Safety;

/// <summary>
/// The lexical rules that differ between engines. Tokenizing with another engine's rules is how
/// multi-statement input or a disguised function name slips past a guard (e.g. "[" is an identifier
/// quote in SQLite but an array subscript in PostgreSQL, and "@" is a parameter prefix in SQLite but
/// an operator in PostgreSQL), so every engine supplies its own syntax.
/// </summary>
/// <param name="Name">Engine name, for messages.</param>
/// <param name="NestedBlockComments">Block comments nest (PostgreSQL).</param>
/// <param name="EscapeStringPrefix"><c>E'...'</c> strings with backslash escapes (PostgreSQL).</param>
/// <param name="DollarQuotedStrings"><c>$tag$...$tag$</c> strings (PostgreSQL).</param>
/// <param name="BracketAndBacktickIdentifiers"><c>[name]</c> and <c>`name`</c> identifiers (SQLite).</param>
/// <param name="NamedParameters"><c>@name</c>, <c>:name</c> and <c>$name</c> parameters (SQLite).</param>
/// <param name="CarriageReturnEndsLineComment">A CR alone ends a <c>--</c> comment (PostgreSQL).</param>
/// <param name="UnicodeEscapes"><c>U&amp;"..."</c> / <c>U&amp;'...'</c> exist and are refused, since an
/// escaped identifier could spell a blocked function name (PostgreSQL).</param>
public sealed record SqlSyntax(
    string Name,
    bool NestedBlockComments,
    bool EscapeStringPrefix,
    bool DollarQuotedStrings,
    bool BracketAndBacktickIdentifiers,
    bool NamedParameters,
    bool CarriageReturnEndsLineComment,
    bool UnicodeEscapes)
{
    public static readonly SqlSyntax PostgreSql = new(
        "PostgreSQL",
        NestedBlockComments: true,
        EscapeStringPrefix: true,
        DollarQuotedStrings: true,
        BracketAndBacktickIdentifiers: false,
        NamedParameters: false,
        CarriageReturnEndsLineComment: true,
        UnicodeEscapes: true);

    public static readonly SqlSyntax Sqlite = new(
        "SQLite",
        NestedBlockComments: false,
        EscapeStringPrefix: false,
        DollarQuotedStrings: false,
        BracketAndBacktickIdentifiers: true,
        NamedParameters: true,
        CarriageReturnEndsLineComment: false,
        UnicodeEscapes: false);
}
