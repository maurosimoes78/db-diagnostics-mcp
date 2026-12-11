using DbDiagnostics.Sqlite;

namespace DbDiagnostics.Tests.Sqlite;

public sealed class SqlTextAnalysisTests
{
    [Fact]
    public void Extracts_where_and_on_clauses()
    {
        var predicates = SqlTextAnalysis.Predicates(
            "SELECT * FROM orders o JOIN customers c ON c.id = o.customer_id WHERE o.status = 'paid' ORDER BY o.id LIMIT 5");

        Assert.Equal("c.id = o.customer_id AND o.status = 'paid'", predicates);
    }

    [Fact]
    public void Keeps_subqueries_inside_the_enclosing_clause()
    {
        var predicates = SqlTextAnalysis.Predicates(
            "SELECT * FROM (SELECT * FROM orders WHERE total > 10) AS t WHERE t.status = 'x'");

        Assert.Equal("total > 10 AND t.status = 'x'", predicates);
    }

    [Fact]
    public void Maps_aliases_to_tables()
    {
        var aliases = SqlTextAnalysis.TableAliases("SELECT * FROM main.orders AS o JOIN customers c ON c.id = o.customer_id WHERE 1 = 1");

        Assert.Equal("orders", aliases["o"]);
        Assert.Equal("customers", aliases["c"]);
        Assert.Equal("orders", aliases["orders"]);
        Assert.False(aliases.ContainsKey("WHERE"));
    }

    [Theory]
    [InlineData("SCAN orders", "SCAN", "orders", null, null, true)]
    [InlineData("SCAN TABLE orders AS o", "SCAN", "orders", "o", null, true)]
    [InlineData("SEARCH o USING INDEX ix_orders_customer_id (customer_id=?)", "SEARCH", "o", null, "ix_orders_customer_id", false)]
    [InlineData("SCAN o USING COVERING INDEX ix_x", "SCAN", "o", null, "ix_x", false)]
    [InlineData("SEARCH c USING INTEGER PRIMARY KEY (rowid=?)", "SEARCH", "c", null, "INTEGER PRIMARY KEY", false)]
    [InlineData("SCAN CTE recent", null, null, null, null, false)]
    [InlineData("USE TEMP B-TREE FOR ORDER BY", null, null, null, null, false)]
    public void Parses_plan_details(string detail, string? verb, string? relation, string? alias, string? index, bool fullScan)
    {
        var parsed = SqlitePlanDetail.Parse(detail);

        Assert.Equal((verb, relation, alias, index, fullScan), (parsed.Verb, parsed.Relation, parsed.Alias, parsed.IndexName, parsed.IsFullTableScan));
    }
}
