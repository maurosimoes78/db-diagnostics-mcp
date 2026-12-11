using System.Data.Common;
using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Schema;

namespace DbDiagnostics.Sqlite;

/// <summary>Reads SQLite metadata through sqlite_master and the table-valued pragma functions.</summary>
public sealed class SqliteSchemaInspector : ISchemaInspector
{
    private const string MainSchema = "main";
    private readonly IReadOnlySession _session;

    public SqliteSchemaInspector(IReadOnlySession session) => _session = session;

    public Task<IReadOnlyList<TableSummary>> ListTablesAsync(CancellationToken cancellationToken) =>
        _session.RunAsync(
            (command, ct) => command
                .WithQuery("SELECT name, type FROM sqlite_master WHERE type IN ('table', 'view') AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\' ORDER BY name")
                .ReadListAsync(r => new TableSummary(MainSchema, r.GetString(0), r.GetString(1), null), ct),
            cancellationToken);

    public Task<TableInfo?> DescribeTableAsync(string table, CancellationToken cancellationToken)
    {
        var name = TableName.Parse(table);
        var schema = name.Schema ?? MainSchema;
        return _session.RunAsync(
            async (command, ct) =>
            {
                var found = await command
                    .WithQuery($"SELECT name FROM {SqlIdentifier.Quote(schema)}.sqlite_master WHERE type IN ('table', 'view') AND name = @table COLLATE NOCASE", ("@table", name.Name))
                    .ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (found is not string canonical)
                {
                    return null;
                }

                var columns = await command
                    .WithQuery("SELECT name, type, \"notnull\", dflt_value, pk FROM pragma_table_info(@table, @schema) ORDER BY cid", ("@table", canonical), ("@schema", schema))
                    .ReadListAsync(r => new ColumnInfo(r.GetString(0), r.GetString(1), r.GetInt64(2) == 0, NullableString(r, 3), r.GetInt64(4) > 0), ct)
                    .ConfigureAwait(false);
                var indexes = await ReadIndexesAsync(command, schema, canonical, ct).ConfigureAwait(false);
                var foreignKeys = await ReadForeignKeysAsync(command, schema, canonical, ct).ConfigureAwait(false);
                return new TableInfo(schema, canonical, columns, indexes, foreignKeys);
            },
            cancellationToken);
    }

    private static async Task<IReadOnlyList<IndexInfo>> ReadIndexesAsync(DbCommand command, string schema, string table, CancellationToken ct)
    {
        var headers = await command
            .WithQuery(
                "SELECT il.name, il.\"unique\", il.origin, m.sql FROM pragma_index_list(@table, @schema) AS il " +
                $"LEFT JOIN {SqlIdentifier.Quote(schema)}.sqlite_master AS m ON m.type = 'index' AND m.name = il.name ORDER BY il.name",
                ("@table", table),
                ("@schema", schema))
            .ReadListAsync(r => (Name: r.GetString(0), Unique: r.GetInt64(1) == 1, Primary: r.GetString(2) == "pk", Sql: NullableString(r, 3)), ct)
            .ConfigureAwait(false);

        var indexes = new List<IndexInfo>();
        foreach (var header in headers)
        {
            var columns = await command
                .WithQuery("SELECT name FROM pragma_index_info(@index, @schema) ORDER BY seqno", ("@index", header.Name), ("@schema", schema))
                .ReadListAsync(r => NullableString(r, 0) ?? "<expression>", ct)
                .ConfigureAwait(false);
            indexes.Add(new IndexInfo(header.Name, columns, header.Unique, header.Primary, header.Sql));
        }

        return indexes;
    }

    private static async Task<IReadOnlyList<ForeignKeyInfo>> ReadForeignKeysAsync(DbCommand command, string schema, string table, CancellationToken ct)
    {
        var rows = await command
            .WithQuery("SELECT id, \"table\", \"from\", \"to\", on_update, on_delete FROM pragma_foreign_key_list(@table, @schema) ORDER BY id, seq", ("@table", table), ("@schema", schema))
            .ReadListAsync(r => (Id: r.GetInt64(0), Target: r.GetString(1), From: r.GetString(2), To: NullableString(r, 3), OnUpdate: r.GetString(4), OnDelete: r.GetString(5)), ct)
            .ConfigureAwait(false);

        return rows
            .GroupBy(r => r.Id)
            .Select(g => new ForeignKeyInfo(
                $"fk_{table}_{g.Key}",
                g.Select(r => r.From).ToArray(),
                g.First().Target,
                g.Select(r => r.To ?? "<primary key>").ToArray(),
                g.First().OnDelete,
                g.First().OnUpdate))
            .ToArray();
    }

    private static string? NullableString(DbDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
}
