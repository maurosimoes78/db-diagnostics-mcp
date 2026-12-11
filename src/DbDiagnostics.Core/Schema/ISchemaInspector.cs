namespace DbDiagnostics.Core.Schema;

/// <summary>Reads catalog metadata. Implemented once per database engine (Strategy).</summary>
public interface ISchemaInspector
{
    Task<IReadOnlyList<TableSummary>> ListTablesAsync(CancellationToken cancellationToken);

    /// <summary>Describes a table by plain or schema-qualified name; returns null when it does not exist.</summary>
    Task<TableInfo?> DescribeTableAsync(string table, CancellationToken cancellationToken);
}
