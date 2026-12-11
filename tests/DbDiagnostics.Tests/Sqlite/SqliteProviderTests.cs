using DbDiagnostics.Core;
using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Indexing;
using DbDiagnostics.Core.Safety;
using DbDiagnostics.Sqlite;
using DbDiagnostics.Tests.Support;
using Microsoft.Data.Sqlite;

namespace DbDiagnostics.Tests.Sqlite;

[Collection(SqliteDemoGroup.Name)]
public sealed class SqliteProviderTests
{
    private readonly SqliteDemoDatabase _database;

    public SqliteProviderTests(SqliteDemoDatabase database) => _database = database;

    [Fact]
    public async Task Lists_tables()
    {
        var tables = await new SqliteSchemaInspector(_database.CreateSession()).ListTablesAsync(CancellationToken.None);

        Assert.Equal(["customers", "order_items", "orders", "products"], tables.Select(t => t.Name));
    }

    [Fact]
    public async Task Describes_columns_indexes_and_foreign_keys()
    {
        var table = await new SqliteSchemaInspector(_database.CreateSession()).DescribeTableAsync("ORDERS", CancellationToken.None);

        Assert.NotNull(table);
        Assert.Equal("orders", table.Name);
        Assert.Equal(["id", "customer_id", "status", "total", "created_at"], table.Columns.Select(c => c.Name));
        Assert.True(table.Columns[0].IsPrimaryKey);
        Assert.False(table.Columns[2].IsNullable);
        var index = Assert.Single(table.Indexes);
        Assert.Equal(("ix_orders_customer_id", "customer_id"), (index.Name, index.Columns.Single()));
        var fk = Assert.Single(table.ForeignKeys);
        Assert.Equal(("customers", "CASCADE"), (fk.ReferencedTable, fk.OnDelete));
    }

    [Fact]
    public async Task Describes_composite_keys_and_unknown_tables()
    {
        var inspector = new SqliteSchemaInspector(_database.CreateSession());

        var items = await inspector.DescribeTableAsync("main.order_items", CancellationToken.None);
        Assert.Equal(2, items!.ForeignKeys.Count);
        Assert.Contains(items.Indexes, i => i.IsPrimary && i.Columns.SequenceEqual(["order_id", "product_id"]));
        Assert.Null(await inspector.DescribeTableAsync("nope", CancellationToken.None));
    }

    [Fact]
    public async Task Explains_a_full_scan()
    {
        var plan = await new SqliteQueryExplainer(_database.CreateSession())
            .ExplainAsync("SELECT * FROM orders WHERE status = 'paid'", analyze: false, CancellationToken.None);

        Assert.False(plan.Analyzed);
        Assert.Contains("SCAN orders", plan.RawPlan, StringComparison.Ordinal);
        Assert.Null(plan.ExecutionTimeMs);
    }

    [Fact]
    public async Task Analyze_executes_the_query_and_counts_rows()
    {
        var plan = await new SqliteQueryExplainer(_database.CreateSession())
            .ExplainAsync("SELECT * FROM orders WHERE status = 'paid'", analyze: true, CancellationToken.None);

        Assert.True(plan.Analyzed);
        Assert.Equal(1000, plan.Root.ActualRows);
        Assert.NotNull(plan.ExecutionTimeMs);
    }

    [Fact]
    public async Task Suggests_index_for_filtered_scan_and_none_for_indexed_lookup()
    {
        var session = _database.CreateSession();
        var explainer = new SqliteQueryExplainer(session);
        var advisor = new IndexAdvisor(new SqliteFullScanDetector(), new SqliteSchemaInspector(session), new AnsiSqlDialect(SqlSyntax.Sqlite));

        var slow = await explainer.ExplainAsync(
            "SELECT o.id, c.name FROM orders AS o JOIN customers c ON c.id = o.customer_id WHERE o.status = 'paid' AND o.created_at >= '2025-06-01'",
            analyze: false,
            CancellationToken.None);
        var suggestion = Assert.Single(await advisor.SuggestAsync(slow, CancellationToken.None));
        Assert.Equal("main.orders", suggestion.Table);
        Assert.Equal(["status", "created_at"], suggestion.Columns);
        Assert.Equal("CREATE INDEX \"ix_orders_status_created_at\" ON \"main\".\"orders\" (\"status\", \"created_at\");", suggestion.CreateStatement);

        var fast = await explainer.ExplainAsync("SELECT * FROM orders WHERE customer_id = 7", analyze: false, CancellationToken.None);
        Assert.Empty(await advisor.SuggestAsync(fast, CancellationToken.None));
    }

    [Fact]
    public async Task Runner_caps_rows_and_reports_truncation()
    {
        var runner = new QueryRunner(_database.CreateSession(maxRows: 5), new ExecutionLimits { MaxRows = 5 });

        var capped = await runner.RunAsync("SELECT id, status FROM orders ORDER BY id", maxRows: 50, CancellationToken.None);
        Assert.Equal((5, true, 5), (capped.Rows.Count, capped.Truncated, capped.RowLimit));
        Assert.Equal(["id", "status"], capped.Columns);

        var smaller = await runner.RunAsync("SELECT id FROM orders ORDER BY id", maxRows: 2, CancellationToken.None);
        Assert.Equal(2, smaller.Rows.Count);

        var exact = await runner.RunAsync("SELECT id FROM orders WHERE id <= 3", maxRows: null, CancellationToken.None);
        Assert.Equal((3, false), (exact.Rows.Count, exact.Truncated));

        var commented = await runner.RunAsync("WITH t AS (SELECT id FROM orders) SELECT id FROM t ORDER BY id DESC -- newest first", maxRows: 2, CancellationToken.None);
        Assert.Equal(5000L, commented.Rows[0][0]);
    }

    [Theory]
    [InlineData("DELETE FROM orders")]
    [InlineData("UPDATE orders SET status = 'x'")]
    [InlineData("CREATE TABLE evil (id INTEGER)")]
    [InlineData("INSERT INTO products VALUES (999, 'X', 'x', 1)")]
    public async Task Session_blocks_writes_even_without_the_sql_guard(string statement)
    {
        // Deliberately bypasses SqlGuard and the runner: the read-only session is the last line of defence.
        var session = _database.CreateSession();

        var ex = await Assert.ThrowsAsync<DiagnosticsException>(() => session.RunAsync(
            (command, ct) =>
            {
                command.CommandText = statement;
                return command.ExecuteNonQueryAsync(ct);
            },
            CancellationToken.None));
        Assert.Contains("not authorized", ex.Message, StringComparison.OrdinalIgnoreCase);

        await using var check = new SqliteConnection(_database.ConnectionString);
        await check.OpenAsync();
        await using var count = check.CreateCommand();
        count.CommandText = "SELECT (SELECT count(*) FROM orders) || '/' || (SELECT count(*) FROM products) || '/' || (SELECT count(*) FROM sqlite_master WHERE name = 'evil')";
        Assert.Equal("5000/50/0", await count.ExecuteScalarAsync());
    }

    [Theory]
    [InlineData("SELECT 1; COMMIT; PRAGMA query_only = 0; DELETE FROM orders")]
    [InlineData("SELECT 1; ATTACH DATABASE 'other.db' AS other")]
    [InlineData("PRAGMA query_only = 0")]
    [InlineData("SELECT 1; VACUUM INTO '{copy}'")]
    public async Task Engine_refuses_smuggled_statements_even_without_the_guard(string template)
    {
        var copy = Path.Combine(Path.GetDirectoryName(_database.FilePath)!, $"copy-{Guid.NewGuid():N}.db");
        var text = template.Replace("{copy}", copy, StringComparison.Ordinal);
        var session = _database.CreateSession();

        await Assert.ThrowsAsync<DiagnosticsException>(() => session.RunAsync(
            async (command, ct) =>
            {
                command.CommandText = text;
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.NextResultAsync(ct))
                {
                }

                return 0;
            },
            CancellationToken.None));
        Assert.False(File.Exists(copy));
    }

    [Fact]
    public async Task Configured_extra_functions_are_refused_by_the_engine()
    {
        var session = _database.CreateSession(safety: new SafetyOptions { AdditionalDeniedFunctions = ["upper"] });
        var runner = new QueryRunner(session, new ExecutionLimits());

        var ex = await Assert.ThrowsAsync<DiagnosticsException>(() => runner.RunAsync("SELECT upper(name) FROM customers", null, CancellationToken.None));
        Assert.Contains("not authorized", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Non_finite_numbers_come_back_as_text()
    {
        var runner = new QueryRunner(_database.CreateSession(), new ExecutionLimits());

        var result = await runner.RunAsync("SELECT 1e999 AS inf, -1e999 AS neg", null, CancellationToken.None);

        Assert.Equal(new object?[] { "Infinity", "-Infinity" }, result.Rows[0]);
    }

    [Fact]
    public void Arrays_are_capped_without_losing_their_first_element()
    {
        var wide = (object?[])QueryRunner.ToCappedValue(Enumerable.Range(0, 1000).Select(i => $"item-{i}").ToArray(), 50)!;
        Assert.True(wide.Length < 20);
        Assert.Equal("item-0", wide[0]);
        Assert.Equal("…[truncated]", wide[^1]);

        var single = (object?[])QueryRunner.ToCappedValue(new[] { new string('x', 500) }, 50)!;
        Assert.StartsWith(new string('x', 50), (string)single[0]!, StringComparison.Ordinal);

        var grid = (object?[])QueryRunner.ToCappedValue(new[,] { { 1, 2 }, { 3, 4 } }, 500)!;
        Assert.Equal(new object?[] { 3, 4 }, (object?[])grid[1]!);
    }

    [Fact]
    public async Task A_cut_cell_alone_marks_the_result_truncated()
    {
        var runner = new QueryRunner(_database.CreateSession(), new ExecutionLimits { MaxCellLength = 100 });

        var result = await runner.RunAsync("SELECT printf('%.500c', 'x') AS long_text", null, CancellationToken.None);

        Assert.Single(result.Rows);
        Assert.True(result.Truncated);
    }

    [Fact]
    public async Task Long_text_cells_are_cut_and_the_result_budget_stops_reading()
    {
        var limits = new ExecutionLimits { MaxRows = 100, MaxCellLength = 100, MaxResultCharacters = 1000 };
        var runner = new QueryRunner(_database.CreateSession(), limits);

        var result = await runner.RunAsync("SELECT printf('%.500c', 'x') AS long_text, id FROM orders", null, CancellationToken.None);

        Assert.StartsWith(new string('x', 100), (string)result.Rows[0][0]!, StringComparison.Ordinal);
        Assert.EndsWith("[truncated]", (string)result.Rows[0][0]!, StringComparison.Ordinal);
        Assert.True(result.Truncated);
        Assert.InRange(result.Rows.Count, 1, 15);
    }

    [Fact]
    public async Task Huge_values_are_refused()
    {
        var runner = new QueryRunner(_database.CreateSession(), new ExecutionLimits());

        await Assert.ThrowsAsync<DiagnosticsException>(() => runner.RunAsync("SELECT length(randomblob(500000000))", null, CancellationToken.None));
    }

    [Fact]
    public async Task Guarded_runner_rejects_before_touching_the_database()
    {
        var runner = new GuardedQueryRunner(new QueryRunner(_database.CreateSession(), new ExecutionLimits()), SqlGuard.CreateDefault(new SafetyOptions(), SqlSyntax.Sqlite));

        var ex = await Assert.ThrowsAsync<SqlRejectedException>(() => runner.RunAsync("SELECT 1; DELETE FROM orders", null, CancellationToken.None));
        Assert.Contains("single statement", ex.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Long_running_queries_are_interrupted_by_the_timeout()
    {
        var runner = new QueryRunner(_database.CreateSession(timeoutSeconds: 1), new ExecutionLimits { CommandTimeoutSeconds = 1 });
        const string endless = "WITH RECURSIVE r(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM r) SELECT count(*) FROM r";

        var started = DateTime.UtcNow;
        var ex = await Assert.ThrowsAsync<DiagnosticsException>(() => runner.RunAsync(endless, null, CancellationToken.None));

        Assert.Contains("timeout", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.InRange(DateTime.UtcNow - started, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void File_databases_are_opened_read_only()
    {
        var connectionString = SqliteReadOnlySession.BuildConnectionString("Data Source=app.db");

        Assert.Equal(SqliteOpenMode.ReadOnly, new SqliteConnectionStringBuilder(connectionString).Mode);
        Assert.Throws<DiagnosticsException>(() => SqliteReadOnlySession.BuildConnectionString(" "));
    }
}
