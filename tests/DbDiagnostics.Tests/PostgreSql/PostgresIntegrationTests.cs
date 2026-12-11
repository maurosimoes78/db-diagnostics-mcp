using DbDiagnostics.Core;
using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Providers;
using DbDiagnostics.Core.Redaction;
using DbDiagnostics.Core.Safety;
using DbDiagnostics.PostgreSql;
using DbDiagnostics.Server.Composition;

namespace DbDiagnostics.Tests.PostgreSql;

/// <summary>Runs only when DBDIAG_TEST_POSTGRES holds a connection string (see docker-compose.yml).</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string Variable = "DBDIAG_TEST_POSTGRES";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
        {
            Skip = $"Set {Variable} to a PostgreSQL connection string to run this test.";
        }
    }
}

/// <summary>Theory counterpart of <see cref="PostgresFactAttribute"/>.</summary>
public sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable)))
        {
            Skip = $"Set {PostgresFactAttribute.Variable} to a PostgreSQL connection string to run this test.";
        }
    }
}

public sealed class PostgresIntegrationTests
{
    private static DiagnosticsOptions Options(int timeoutSeconds = 10, string? connectionSuffix = null) => new()
    {
        Database = new DatabaseOptions { Provider = "postgres", ConnectionString = Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable)! + connectionSuffix },
        Limits = new ExecutionLimits { CommandTimeoutSeconds = timeoutSeconds, MaxRows = 10 },
    };

    private static DatabaseToolkit Toolkit(int timeoutSeconds = 10)
    {
        var options = Options(timeoutSeconds);
        return DatabaseToolkitProvider.Build(
            new PostgresProviderFactory(),
            options,
            RedactionFactory.CreateTextRedactor(options.Redaction),
            RedactionFactory.CreateColumnPolicy(options.Redaction));
    }

    [PostgresFact]
    public async Task Inspects_schema()
    {
        var toolkit = Toolkit();

        var tables = await toolkit.Schema.ListTablesAsync(CancellationToken.None);
        Assert.Contains(tables, t => t is { Schema: "public", Name: "orders", Kind: "table" });

        var orders = await toolkit.Schema.DescribeTableAsync("public.orders", CancellationToken.None);
        Assert.NotNull(orders);
        Assert.Equal(["id", "customer_id", "status", "total", "created_at"], orders.Columns.Select(c => c.Name));
        Assert.Contains(orders.Indexes, i => i.IsPrimary && i.Columns.SequenceEqual(["id"]));
        Assert.Contains(orders.Indexes, i => i.Name == "ix_orders_customer_id");
        var fk = Assert.Single(orders.ForeignKeys);
        Assert.Equal(("public.customers", "CASCADE"), (fk.ReferencedTable, fk.OnDelete));
        Assert.Null(await toolkit.Schema.DescribeTableAsync("missing", CancellationToken.None));
        Assert.Equal("orders", (await toolkit.Schema.DescribeTableAsync("Orders", CancellationToken.None))?.Name);
    }

    [PostgresFact]
    public async Task Explain_analyze_and_index_advice()
    {
        var toolkit = Toolkit();
        const string sql = "SELECT * FROM orders WHERE status = 'pending' AND created_at >= '2025-06-01'";

        var plan = await toolkit.Explainer.ExplainAsync(sql, analyze: true, CancellationToken.None);
        Assert.True(plan.Analyzed);
        Assert.NotNull(plan.ExecutionTimeMs);
        Assert.Contains(plan.Root.Descendants(), n => n.Operation.Contains("Seq Scan", StringComparison.Ordinal));

        var advice = await toolkit.IndexAdvice.AdviseAsync(sql, analyze: true, CancellationToken.None);
        var suggestion = Assert.Single(advice.Suggestions);
        Assert.Equal(["status", "created_at"], suggestion.Columns);
        Assert.StartsWith("CREATE INDEX CONCURRENTLY", suggestion.CreateStatement, StringComparison.Ordinal);

        // Literals that look like secrets are masked in the output, yet still analysed correctly.
        var masked = await toolkit.IndexAdvice.AdviseAsync("SELECT * FROM customers WHERE email = 'customer42@example.com'", false, CancellationToken.None);
        Assert.Empty(masked.Suggestions); // email is UNIQUE, hence already indexed
        Assert.DoesNotContain("customer42@example.com", masked.Plan, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task Read_only_transaction_blocks_writes_that_slip_past_the_guard()
    {
        // The demo login is read-only by default; override that so only the session's own
        // SET TRANSACTION READ ONLY can be what blocks the write.
        var options = Options(connectionSuffix: ";Options=-c default_transaction_read_only=off");
        var session = new PostgresReadOnlySession(options.Database, options.Limits);

        // Deliberately bypasses SqlGuard and the runner: the read-only transaction is the last line of defence.
        var write = await Assert.ThrowsAsync<DiagnosticsException>(() => session.RunAsync(
            (command, ct) =>
            {
                command.CommandText = "CREATE TABLE evil (id int)";
                return command.ExecuteNonQueryAsync(ct);
            },
            CancellationToken.None));
        Assert.Contains("25006", write.Message, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task Multiple_statements_are_refused_by_the_server()
    {
        var options = Options();
        var session = new PostgresReadOnlySession(options.Database, options.Limits);

        var ex = await Assert.ThrowsAsync<DiagnosticsException>(() => session.RunAsync(
            (command, ct) =>
            {
                command.CommandText = "SELECT 1; COMMIT; SELECT 2";
                return command.ExecuteScalarAsync(ct);
            },
            CancellationToken.None));
        Assert.Contains("42601", ex.Message, StringComparison.Ordinal);

        await Assert.ThrowsAsync<SqlRejectedException>(() =>
            Toolkit().Explainer.ExplainAsync("SELECT ARRAY['a]'] ; COMMIT; DELETE FROM orders; --']", false, CancellationToken.None));
    }

    [PostgresTheory]
    [InlineData("SELECT pg_sleep(0)")]
    [InlineData("SELECT * FROM pg_sleep(0)")]
    [InlineData("SELECT \"pg_catalog\".\"pg_sleep\"(0)")]
    [InlineData("SELECT count(*) FROM orders WHERE pg_try_advisory_lock(id)")]
    [InlineData("SELECT * FROM ts_stat('SELECT to_tsvector(name) FROM products')")]
    [InlineData("SELECT setseed(0.5)")]
    [InlineData("SELECT \"touch order\"(id) FROM orders LIMIT 1")]
    [InlineData("SELECT 1 OFFSET length(\"touch order\"(1)::text) - 1")]
    [InlineData("SELECT * FROM (VALUES (1), (\"touch order\"(2))) AS v(x)")]
    public async Task Engine_level_audit_refuses_denied_or_volatile_calls_the_guard_never_saw(string sql)
    {
        // Deliberately bypasses SqlGuard: PostgreSQL's own parse of the statement is checked.
        var options = Options();
        var deniedFunctions = DeniedFunctionList.FromOptions(options.Safety);
        var runner = new QueryRunner(new PostgresReadOnlySession(options.Database, options.Limits), options.Limits, new PostgresPlanAuditor(deniedFunctions));
        var explainer = new PostgresQueryExplainer(new PostgresReadOnlySession(options.Database, options.Limits), new PostgresPlanAuditor(deniedFunctions));

        await Assert.ThrowsAsync<SqlRejectedException>(() => runner.RunAsync(sql, null, CancellationToken.None));
        await Assert.ThrowsAsync<SqlRejectedException>(() => explainer.ExplainAsync(sql, analyze: true, CancellationToken.None));
    }

    [PostgresFact]
    public async Task Harmless_volatile_and_stable_functions_are_allowed()
    {
        var result = await Toolkit().Runner.RunAsync("SELECT random() < 2 AS ok, now() IS NOT NULL AS has_time, lower(name) FROM products LIMIT 1", null, CancellationToken.None);
        Assert.Equal(true, result.Rows[0][0]);

        // Text that merely looks like a call inside a literal is not a call.
        var literal = await Toolkit().Runner.RunAsync("SELECT count(*) FROM orders WHERE status LIKE '%nextval(%'", null, CancellationToken.None);
        Assert.Equal(0L, literal.Rows[0][0]);
    }

    [PostgresFact]
    public async Task Diagnostic_catalog_views_and_awkward_values_work()
    {
        var toolkit = Toolkit();

        var locks = await toolkit.Runner.RunAsync("SELECT count(*) FROM pg_locks", null, CancellationToken.None);
        Assert.True((long)locks.Rows[0][0]! >= 1);

        var odd = await toolkit.Runner.RunAsync(
            "SELECT age(timestamptz '2025-03-01', created_at) AS age, 'NaN'::numeric AS nan, to_jsonb(p) AS doc FROM orders o JOIN products p ON p.id = 1 LIMIT 1",
            null,
            CancellationToken.None);
        Assert.Contains("not representable", (string)odd.Rows[0][0]!, StringComparison.Ordinal);
        Assert.Contains("not representable", (string)odd.Rows[0][1]!, StringComparison.Ordinal);
        Assert.Contains("SKU-0001", (string)odd.Rows[0][2]!, StringComparison.Ordinal);

        var typed = await toolkit.Runner.RunAsync(
            "SELECT 'express'::delivery_speed AS speed, 'NaN'::float8 AS nan, 'Infinity'::float4 AS inf",
            null,
            CancellationToken.None);
        Assert.Equal(new object?[] { "express", "NaN", "Infinity" }, typed.Rows[0]);

        var arrays = await toolkit.Runner.RunAsync(
            "SELECT ARRAY[1, 2] AS ids, ARRAY['bob@example.com', NULL, 'plain'] AS notes, ARRAY[1, NULL] AS gaps, pg_blocking_pids(pg_backend_pid()) AS blockers, ARRAY[[1, 2], [3, 4]] AS grid",
            null,
            CancellationToken.None);
        Assert.Equal(new object?[] { 1, 2 }, (object?[])arrays.Rows[0][0]!);
        Assert.Equal(new object?[] { "***@***", null, "plain" }, (object?[])arrays.Rows[0][1]!);
        Assert.Equal(new object?[] { 1, null }, (object?[])arrays.Rows[0][2]!);
        Assert.Empty((object?[])arrays.Rows[0][3]!);
        var grid = (object?[])arrays.Rows[0][4]!;
        Assert.Equal(new object?[] { 3, 4 }, (object?[])grid[1]!);

        var analyzed = await toolkit.Explainer.ExplainAsync("SELECT lower(name), count(*) FROM products GROUP BY 1", analyze: true, CancellationToken.None);
        Assert.True(analyzed.Analyzed);
    }

    [PostgresFact]
    public async Task Huge_values_are_cut_and_the_sample_stays_bounded()
    {
        var result = await Toolkit().Runner.RunAsync("SELECT repeat('x', 5000000) AS big, row_to_json(c) AS doc FROM customers c", 5, CancellationToken.None);

        Assert.Equal(5, result.Rows.Count);
        var big = Assert.IsType<string>(result.Rows[0][0]);
        Assert.True(big.Length < 5000);
        Assert.EndsWith("[truncated]", big, StringComparison.Ordinal);
        Assert.DoesNotContain("pbkdf2", (string)result.Rows[0][1]!, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task Error_messages_do_not_echo_values()
    {
        var ex = await Assert.ThrowsAsync<DiagnosticsException>(() =>
            Toolkit().Runner.RunAsync("SELECT CAST(password_hash AS int) FROM customers", null, CancellationToken.None));

        Assert.DoesNotContain("pbkdf2", ex.Message, StringComparison.Ordinal);
        Assert.Contains("22P02", ex.Message, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task Statement_timeout_is_enforced()
    {
        var options = Options(timeoutSeconds: 1);
        var runner = new QueryRunner(new PostgresReadOnlySession(options.Database, options.Limits), options.Limits);

        var ex = await Assert.ThrowsAsync<DiagnosticsException>(() =>
            runner.RunAsync("SELECT count(*) FROM orders a CROSS JOIN orders b", null, CancellationToken.None));
        Assert.Contains("timeout", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Sampling_is_limited_and_redacted()
    {
        var result = await Toolkit().Runner.RunAsync("SELECT id, email, password_hash FROM customers ORDER BY id", 50, CancellationToken.None);

        Assert.Equal((10, true), (result.Rows.Count, result.Truncated));
        Assert.Equal("***@***", result.Rows[0][1]);
        Assert.Equal("***", result.Rows[0][2]);
    }
}
