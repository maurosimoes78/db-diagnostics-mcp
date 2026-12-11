using DbDiagnostics.Core.Safety;

namespace DbDiagnostics.Tests.Safety;

public sealed class SqlGuardTests
{
    private readonly SqlGuard _guard = SqlGuard.CreateDefault(new SafetyOptions(), SqlSyntax.PostgreSql);
    private readonly SqlGuard _sqliteGuard = SqlGuard.CreateDefault(new SafetyOptions(), SqlSyntax.Sqlite);

    [Theory]
    [InlineData("SELECT * FROM orders WHERE status = 'pending'")]
    [InlineData("select id from orders;")]
    [InlineData("WITH recent AS (SELECT * FROM orders WHERE created_at > '2025-01-01') SELECT count(*) FROM recent")]
    [InlineData("(SELECT 1) UNION ALL (SELECT 2)")]
    [InlineData("SELECT 'please DELETE me' AS note, \"update\" FROM t")]
    [InlineData("SELECT 1 -- DROP TABLE orders")]
    [InlineData("SELECT replace(name, 'a', 'b') FROM customers")]
    [InlineData("SELECT begin, release, lock, analyze FROM events")]
    public void Accepts_read_only_selects(string sql) =>
        Assert.True(_guard.Validate(sql).IsValid, _guard.Validate(sql).Reason);

    [Theory]
    [InlineData("", "empty")]
    [InlineData(";", "empty")]
    [InlineData("DELETE FROM orders", "only SELECT")]
    [InlineData("UPDATE orders SET status = 'x'", "only SELECT")]
    [InlineData("INSERT INTO t VALUES (1)", "only SELECT")]
    [InlineData("DROP TABLE orders", "only SELECT")]
    [InlineData("EXPLAIN ANALYZE SELECT 1", "only SELECT")]
    [InlineData("PRAGMA writable_schema = 1", "only SELECT")]
    [InlineData("SELECT 1; DROP TABLE orders", "single statement")]
    [InlineData("SELECT 1; SELECT 2", "single statement")]
    [InlineData("WITH gone AS (DELETE FROM orders RETURNING *) SELECT * FROM gone", "DELETE")]
    [InlineData("WITH x AS (UPDATE t SET a = 1 RETURNING a) SELECT * FROM x", "UPDATE")]
    [InlineData("SELECT * INTO backup FROM orders", "INTO")]
    [InlineData("SELECT * FROM orders FOR UPDATE", "row-locking")]
    [InlineData("SELECT * FROM orders FOR SHARE", "row-locking")]
    [InlineData("SELECT * FROM orders FOR NO KEY UPDATE", "row-locking")]
    [InlineData("SELECT pg_sleep(60)", "pg_sleep")]
    [InlineData("SELECT PG_CATALOG.pg_terminate_backend(123)", "pg_terminate_backend")]
    [InlineData("SELECT nextval('orders_id_seq')", "nextval")]
    [InlineData("SELECT set_config('statement_timeout', '0', false)", "set_config")]
    [InlineData("SELECT \"pg_read_file\"('/etc/passwd')", "pg_read_file")]
    [InlineData("SELECT load_extension('evil')", "load_extension")]
    [InlineData("SELECT * FROM big) AS b, (SELECT 1", "unbalanced")]
    [InlineData("SELECT U&\"pg\\005Fterminate\\005Fbackend\"(pid) FROM pg_stat_activity", "Unicode-escaped")]
    [InlineData("SELECT u&'x'", "Unicode-escaped")]
    [InlineData("SELECT 1 --\r, pg_terminate_backend(pid) FROM pg_stat_activity", "pg_terminate_backend")]
    [InlineData("SELECT $\u20ac$$ $\u20ac$, pg_sleep(10) -- $$", "pg_sleep")]
    [InlineData("SELECT @pg_terminate_backend(pid)::int FROM pg_stat_activity", "pg_terminate_backend")]
    [InlineData("SELECT count(* FROM t", "unbalanced")]
    [InlineData("SELECT pg_advisory_lock_shared(1)", "pg_advisory_lock_shared")]
    [InlineData("SELECT dblink_connect_u('host=x')", "dblink_connect_u")]
    [InlineData("SELECT ARRAY['a]'] ; COMMIT; DELETE FROM orders; --']", "single statement")]
    [InlineData("SELECT 'unterminated", "Unterminated")]
    public void Rejects_anything_that_is_not_a_plain_select(string sql, string reasonFragment)
    {
        var result = _guard.Validate(sql);

        Assert.False(result.IsValid);
        Assert.Contains(reasonFragment, result.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("SELECT 1 /* /* */ ; COMMIT; PRAGMA query_only=0; -- */")]
    [InlineData(@"SELECT e'\' FROM (SELECT 1 e); COMMIT; --'")]
    [InlineData("SELECT 1; ATTACH DATABASE 'x.db' AS x")]
    public void Sqlite_guard_sees_statements_that_postgres_syntax_would_hide(string sql) =>
        Assert.False(_sqliteGuard.Validate(sql).IsValid);

    [Fact]
    public void Enforces_maximum_length()
    {
        var guard = SqlGuard.CreateDefault(new SafetyOptions { MaxSqlLength = 20 }, SqlSyntax.PostgreSql);

        Assert.False(guard.Validate("SELECT * FROM a_rather_long_table_name").IsValid);
    }

    [Fact]
    public void Honours_additional_denied_functions()
    {
        var guard = SqlGuard.CreateDefault(new SafetyOptions { AdditionalDeniedFunctions = ["audit_touch"] }, SqlSyntax.PostgreSql);

        Assert.False(guard.Validate("SELECT audit_touch(1)").IsValid);
    }

    [Fact]
    public void EnsureValid_strips_trailing_semicolons_and_throws_on_rejection()
    {
        Assert.Equal("SELECT 1", _guard.EnsureValid("  SELECT 1;;  "));
        Assert.Equal("SELECT 1", _guard.EnsureValid("SELECT 1; -- trailing note"));
        Assert.Equal("SELECT 1 -- note", _guard.EnsureValid("SELECT 1 -- note"));

        var ex = Assert.Throws<SqlRejectedException>(() => _guard.EnsureValid("DELETE FROM t"));
        Assert.StartsWith("Query rejected:", ex.Message, StringComparison.Ordinal);
    }
}
