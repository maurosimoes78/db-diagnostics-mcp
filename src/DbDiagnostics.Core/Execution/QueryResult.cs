namespace DbDiagnostics.Core.Execution;

public sealed record QueryResult(
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<object?>> Rows,
    int RowLimit,
    bool Truncated)
{
    public QueryResult WithRows(IReadOnlyList<IReadOnlyList<object?>> rows) => this with { Rows = rows };
}
