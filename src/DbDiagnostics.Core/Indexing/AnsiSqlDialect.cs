using DbDiagnostics.Core.Safety;
using DbDiagnostics.Core.Schema;

namespace DbDiagnostics.Core.Indexing;

/// <summary>
/// Standard double-quoted identifiers and CREATE INDEX syntax. Engines override only the parts
/// that differ (Template Method: <see cref="CreateIndexStatement"/> calls the <see cref="CreateIndexKeyword"/> hook).
/// </summary>
public class AnsiSqlDialect : ISqlDialect
{
    public AnsiSqlDialect(SqlSyntax syntax) => Syntax = syntax;

    public SqlSyntax Syntax { get; }

    protected virtual string CreateIndexKeyword => "CREATE INDEX";

    public string QuoteIdentifier(string identifier) => SqlIdentifier.Quote(identifier);

    public string CreateIndexStatement(string table, string indexName, IReadOnlyList<string> columns)
    {
        var name = TableName.Parse(table);
        var target = name.Schema is null ? QuoteIdentifier(name.Name) : $"{QuoteIdentifier(name.Schema)}.{QuoteIdentifier(name.Name)}";
        return $"{CreateIndexKeyword} {QuoteIdentifier(indexName)} ON {target} ({string.Join(", ", columns.Select(QuoteIdentifier))});";
    }
}
