using DbDiagnostics.PostgreSql;

namespace DbDiagnostics.Tests.PostgreSql;

public sealed class PostgresPlanAuditorTests
{
    [Fact]
    public void Collects_every_function_the_plan_shows_being_called()
    {
        const string plan = """
            [{"Plan": {"Node Type": "Function Scan", "Function Name": "pg_sleep",
              "Output": ["pg_terminate_backend(pid)", "lower((email)::text)", "count(*)"],
              "Filter": "(public.\"dblink_exec\"('x') = 'ok'::text)"}}]
            """;

        var names = PostgresPlanAuditor.FunctionNames(plan);

        Assert.Equal(["count", "dblink_exec", "lower", "pg_sleep", "pg_terminate_backend"], names.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Reads_quoted_names_whole_and_ignores_string_literals()
    {
        const string plan = """
            [{"Plan": {"Output": ["public.\"touch order\"(id)", "\"purge-all\"()"],
              "Filter": "(note ~~ '%nextval(%'::text)"}}]
            """;

        Assert.Equal(["purge-all", "touch order"], PostgresPlanAuditor.FunctionNames(plan).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Statement_tokens_add_calls_the_plan_may_not_print()
    {
        var names = PostgresPlanAuditor.CalledNames("SELECT 1 OFFSET length(\"Touch Order\"(1)::text) - 1 LIMIT Upper_Bound(2)").ToArray();

        Assert.Contains("Touch Order", names);
        Assert.Contains("upper_bound", names);
        Assert.Contains("length", names);
    }

    [Fact]
    public void Plans_without_calls_yield_nothing() =>
        Assert.Empty(PostgresPlanAuditor.FunctionNames("""[{"Plan": {"Node Type": "Seq Scan", "Output": ["id", "status"]}}]"""));
}
