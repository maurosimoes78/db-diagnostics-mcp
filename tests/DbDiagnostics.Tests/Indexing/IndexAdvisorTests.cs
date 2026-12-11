using DbDiagnostics.Core.Indexing;
using DbDiagnostics.Core.Plans;
using DbDiagnostics.Core.Safety;
using DbDiagnostics.Core.Schema;
using DbDiagnostics.PostgreSql;

namespace DbDiagnostics.Tests.Indexing;

public sealed class IndexAdvisorTests
{
    private static readonly TableInfo Orders = new(
        "public",
        "orders",
        [
            new ColumnInfo("id", "integer", false, null, true),
            new ColumnInfo("customer_id", "integer", false, null, false),
            new ColumnInfo("status", "text", false, null, false),
            new ColumnInfo("created_at", "timestamptz", false, null, false),
        ],
        [new IndexInfo("ix_orders_customer_id", ["customer_id"], false, false, null)],
        []);

    [Theory]
    [InlineData("status = 'paid' AND created_at > '2025-01-01'", new[] { "status", "created_at" })]
    [InlineData("created_at >= '2025-01-01' AND status = 'paid'", new[] { "status", "created_at" })]
    [InlineData("((status)::text = 'paid'::text)", new[] { "status" })]
    [InlineData("('paid'::text = (status)::text)", new[] { "status" })]
    [InlineData("status IN ('a', 'b') AND created_at <> 'x'", new[] { "status", "created_at" })]
    [InlineData("(lower(status) = 'x')", new string[0])]
    [InlineData("(lower((status)::text) = 'x'::text)", new string[0])]
    [InlineData("date_trunc('day', created_at) = '2025-01-01' AND status = 'x'", new[] { "status" })]
    [InlineData("coalesce(customer_id, id) = 3", new string[0])]
    [InlineData("((o.status)::text = 'x'::text)", new[] { "status" })]
    [InlineData("(status = 'x') AND (created_at > now())", new[] { "status", "created_at" })]
    [InlineData("o.status = 'x' AND c.created_at > '2025-01-01'", new[] { "status" })]
    [InlineData("o.customer_id = c.id AND o.status = 'x'", new[] { "status" })]
    [InlineData("c.id = o.customer_id AND created_at = CURRENT_DATE", new[] { "created_at" })]
    [InlineData("count(id) > 1", new string[0])]
    [InlineData("1 = 1", new string[0])]
    public void Ranks_equality_columns_before_range_columns(string predicate, string[] expected) =>
        Assert.Equal(expected, IndexAdvisor.RankColumns(predicate, Orders, SqlSyntax.PostgreSql, ["orders", "o"]));

    [Fact]
    public async Task Suggests_an_index_for_a_filtered_sequential_scan()
    {
        var advisor = new IndexAdvisor(new PostgresFullScanDetector(), new StubSchema(Orders), new PostgresDialect());
        var plan = PostgresQueryExplainer.Parse("SELECT ...", true, PlanJson("Seq Scan", "((status)::text = 'pending'::text)", removed: 160000));

        var suggestion = Assert.Single(await advisor.SuggestAsync(plan, CancellationToken.None));

        Assert.Equal("public.orders", suggestion.Table);
        Assert.Equal(["status"], suggestion.Columns);
        Assert.Equal("CREATE INDEX CONCURRENTLY \"ix_orders_status\" ON \"public\".\"orders\" (\"status\");", suggestion.CreateStatement);
        Assert.Contains("160,000 rows removed", suggestion.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Skips_columns_that_already_lead_an_index()
    {
        var advisor = new IndexAdvisor(new PostgresFullScanDetector(), new StubSchema(Orders), new PostgresDialect());
        var plan = PostgresQueryExplainer.Parse("SELECT ...", false, PlanJson("Seq Scan", "(customer_id = 42)", removed: null));

        Assert.Empty(await advisor.SuggestAsync(plan, CancellationToken.None));
    }

    [Fact]
    public async Task Ignores_index_scans_and_unknown_tables()
    {
        var advisor = new IndexAdvisor(new PostgresFullScanDetector(), new StubSchema(null), new PostgresDialect());

        Assert.Empty(await advisor.SuggestAsync(PostgresQueryExplainer.Parse("SELECT ...", false, PlanJson("Index Scan", "(status = 'x')", null)), CancellationToken.None));
        Assert.Empty(await advisor.SuggestAsync(PostgresQueryExplainer.Parse("SELECT ...", false, PlanJson("Seq Scan", "(status = 'x')", null)), CancellationToken.None));
    }

    [Fact]
    public void Parses_postgres_json_plans()
    {
        var plan = PostgresQueryExplainer.Parse("SELECT 1", true, PlanJson("Seq Scan", "(status = 'x')", removed: 10));

        Assert.Equal(1.5, plan.PlanningTimeMs);
        Assert.Equal(42.25, plan.ExecutionTimeMs);
        Assert.Equal("Gather", plan.Root.Operation);
        var scan = Assert.Single(plan.Root.Children);
        Assert.Equal(("orders", "o", 10d, 3d), (scan.Relation, scan.Alias, scan.RowsRemovedByFilter, scan.Loops));
    }

    [Fact]
    public void Index_names_are_sanitised_and_bounded()
    {
        var name = IndexAdvisor.IndexName("Order Lines", [new string('x', 80)]);

        Assert.StartsWith("ix_order_lines_xxx", name, StringComparison.Ordinal);
        Assert.Equal(63, name.Length);
    }

    private static string PlanJson(string nodeType, string filter, double? removed) => $$"""
        [{
          "Plan": {
            "Node Type": "Gather", "Total Cost": 100.0, "Plan Rows": 10,
            "Plans": [{
              "Node Type": "{{nodeType}}", "Relation Name": "orders", "Alias": "o",
              "Total Cost": 90.0, "Plan Rows": 10, "Filter": "{{filter}}",
              "Actual Total Time": 40.0, "Actual Rows": 5, "Actual Loops": 3
              {{(removed is null ? "" : $", \"Rows Removed by Filter\": {removed}")}}
            }]
          },
          "Planning Time": 1.5,
          "Execution Time": 42.25
        }]
        """;

    private sealed class StubSchema(TableInfo? table) : ISchemaInspector
    {
        public Task<IReadOnlyList<TableSummary>> ListTablesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TableSummary>>([]);

        public Task<TableInfo?> DescribeTableAsync(string name, CancellationToken cancellationToken) => Task.FromResult(table);
    }
}
