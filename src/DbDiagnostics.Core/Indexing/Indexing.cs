using DbDiagnostics.Core.Plans;
using DbDiagnostics.Core.Safety;

namespace DbDiagnostics.Core.Indexing;

/// <summary>
/// A table read in full, and the predicate text that filtered it (if any). <paramref name="Qualifiers"/>
/// lists the names (table and alias) that refer to this table inside the predicate, so that
/// "other.column" references to another table are not mistaken for this table's columns.
/// </summary>
public sealed record FullScanFinding(
    string Table,
    string? Predicate,
    double? RowsRead,
    string Evidence,
    IReadOnlyCollection<string>? Qualifiers = null);

/// <summary>Spots full table scans in an engine-specific plan (Strategy per engine).</summary>
public interface IFullScanDetector
{
    IEnumerable<FullScanFinding> Detect(QueryPlan plan);
}

/// <summary>Engine-specific SQL text generation (Strategy per engine).</summary>
public interface ISqlDialect
{
    /// <summary>Lexical rules of the engine, used wherever its SQL text is tokenized.</summary>
    SqlSyntax Syntax { get; }

    string QuoteIdentifier(string identifier);

    /// <summary>Statement the user may run to create the suggested index; it is never executed here.</summary>
    string CreateIndexStatement(string table, string indexName, IReadOnlyList<string> columns);
}

public sealed record IndexSuggestion(
    string Table,
    IReadOnlyList<string> Columns,
    string Reason,
    string CreateStatement);

public interface IIndexAdvisor
{
    Task<IReadOnlyList<IndexSuggestion>> SuggestAsync(QueryPlan plan, CancellationToken cancellationToken);
}
