using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Schema;

namespace DbDiagnostics.PostgreSql;

/// <summary>Reads PostgreSQL metadata from pg_catalog (user schemas only).</summary>
public sealed class PostgresSchemaInspector : ISchemaInspector
{
    private const string ListTablesSql = """
        SELECT n.nspname, c.relname,
               CASE c.relkind WHEN 'r' THEN 'table' WHEN 'p' THEN 'partitioned table' WHEN 'v' THEN 'view'
                              WHEN 'm' THEN 'materialized view' WHEN 'f' THEN 'foreign table' END,
               CASE WHEN c.reltuples >= 0 THEN c.reltuples::bigint END
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'p', 'v', 'm', 'f')
          AND n.nspname NOT IN ('pg_catalog', 'information_schema')
          AND n.nspname NOT LIKE 'pg\_toast%'
          AND n.nspname NOT LIKE 'pg\_temp%'
        ORDER BY n.nspname, c.relname
        """;

    // Resolves "name" through the search_path and "schema.name" in that schema; unquoted names are
    // folded to lower case as PostgreSQL does, preferring an exact match. Returns the table oid.
    private const string FindTableSql = """
        SELECT c.oid::bigint, n.nspname, c.relname
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'p', 'v', 'm', 'f')
          AND c.relname IN ($1, lower($1))
          AND (CASE WHEN $2 = '' THEN n.nspname = ANY (pg_catalog.current_schemas(false)) ELSE n.nspname IN ($2, lower($2)) END)
        ORDER BY c.relname = $1 DESC, n.nspname = $2 DESC, array_position(pg_catalog.current_schemas(false), n.nspname)
        LIMIT 1
        """;

    private const string ColumnsSql = """
        SELECT a.attname,
               pg_catalog.format_type(a.atttypid, a.atttypmod),
               NOT a.attnotnull,
               pg_catalog.pg_get_expr(d.adbin, d.adrelid),
               EXISTS (SELECT 1 FROM pg_catalog.pg_index i WHERE i.indrelid = a.attrelid AND i.indisprimary AND a.attnum = ANY (i.indkey))
        FROM pg_catalog.pg_attribute a
        LEFT JOIN pg_catalog.pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
        WHERE a.attrelid = $1::oid AND a.attnum > 0 AND NOT a.attisdropped
        ORDER BY a.attnum
        """;

    private const string IndexesSql = """
        SELECT ic.relname,
               ARRAY(SELECT COALESCE(a.attname, '<expression>')
                     FROM unnest(i.indkey) WITH ORDINALITY AS k(attnum, ord)
                     LEFT JOIN pg_catalog.pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum
                     WHERE k.ord <= i.indnkeyatts
                     ORDER BY k.ord)::text[],
               i.indisunique, i.indisprimary, pg_catalog.pg_get_indexdef(i.indexrelid)
        FROM pg_catalog.pg_index i
        JOIN pg_catalog.pg_class ic ON ic.oid = i.indexrelid
        WHERE i.indrelid = $1::oid
        ORDER BY ic.relname
        """;

    private const string ForeignKeysSql = """
        SELECT con.conname,
               ARRAY(SELECT a.attname FROM unnest(con.conkey) WITH ORDINALITY AS k(attnum, ord)
                     JOIN pg_catalog.pg_attribute a ON a.attrelid = con.conrelid AND a.attnum = k.attnum ORDER BY k.ord)::text[],
               fn.nspname || '.' || fc.relname,
               ARRAY(SELECT a.attname FROM unnest(con.confkey) WITH ORDINALITY AS k(attnum, ord)
                     JOIN pg_catalog.pg_attribute a ON a.attrelid = con.confrelid AND a.attnum = k.attnum ORDER BY k.ord)::text[],
               con.confdeltype::text, con.confupdtype::text
        FROM pg_catalog.pg_constraint con
        JOIN pg_catalog.pg_class fc ON fc.oid = con.confrelid
        JOIN pg_catalog.pg_namespace fn ON fn.oid = fc.relnamespace
        WHERE con.conrelid = $1::oid AND con.contype = 'f'
        ORDER BY con.conname
        """;

    private readonly IReadOnlySession _session;

    public PostgresSchemaInspector(IReadOnlySession session) => _session = session;

    public Task<IReadOnlyList<TableSummary>> ListTablesAsync(CancellationToken cancellationToken) =>
        _session.RunAsync<IReadOnlyList<TableSummary>>(
            async (command, ct) =>
            {
                return await command.WithQuery(ListTablesSql).ReadListAsync(
                    r => new TableSummary(r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt64(3)),
                    ct).ConfigureAwait(false);
            },
            cancellationToken);

    public Task<TableInfo?> DescribeTableAsync(string table, CancellationToken cancellationToken)
    {
        var name = TableName.Parse(table);
        return _session.RunAsync(
            async (command, ct) =>
            {
                long oid;
                string schema, relation;
                await using (var reader = await command.WithPositionalQuery(FindTableSql, name.Name, name.Schema ?? string.Empty).ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        return null;
                    }

                    oid = reader.GetInt64(0);
                    schema = reader.GetString(1);
                    relation = reader.GetString(2);
                }

                var columns = await command.WithPositionalQuery(ColumnsSql, oid).ReadListAsync(r => new ColumnInfo(r.GetString(0), r.GetString(1), r.GetBoolean(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetBoolean(4)), ct).ConfigureAwait(false);
                var indexes = await command.WithPositionalQuery(IndexesSql, oid).ReadListAsync(r => new IndexInfo(r.GetString(0), r.GetFieldValue<string[]>(1), r.GetBoolean(2), r.GetBoolean(3), r.GetString(4)), ct).ConfigureAwait(false);
                var foreignKeys = await command.WithPositionalQuery(ForeignKeysSql, oid).ReadListAsync(
                    r => new ForeignKeyInfo(r.GetString(0), r.GetFieldValue<string[]>(1), r.GetString(2), r.GetFieldValue<string[]>(3), ReferentialAction(r.GetString(4)), ReferentialAction(r.GetString(5))),
                    ct).ConfigureAwait(false);
                return new TableInfo(schema, relation, columns, indexes, foreignKeys);
            },
            cancellationToken);
    }

    private static string ReferentialAction(string code) => code switch
    {
        "a" => "NO ACTION",
        "r" => "RESTRICT",
        "c" => "CASCADE",
        "n" => "SET NULL",
        "d" => "SET DEFAULT",
        _ => code,
    };
}
