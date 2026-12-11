using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Safety;

namespace DbDiagnostics.PostgreSql;

/// <summary>
/// Engine-level audit run on the exact text before it executes. It gathers every function name the
/// statement may call — from PostgreSQL's verbose plan (the server's own parse, so escapes, comments
/// or quoting cannot disguise a call) and from the statement's tokens (a plan does not print every
/// expression, e.g. LIMIT/OFFSET or the rows of a VALUES list) — and then:
/// <list type="bullet">
/// <item>refuses a name the <see cref="IFunctionPolicy"/> denies;</item>
/// <item>refuses any VOLATILE function found in pg_proc under that name, bar a few harmless
/// pg_catalog ones such as <c>random()</c> — volatile is the default for user functions, so wrappers
/// around side effects are caught without being listed.</item>
/// </list>
/// Limits: functions reached only through a custom operator, cast or aggregate never appear by name,
/// and the planner may evaluate a function wrongly declared IMMUTABLE while planning. A
/// least-privilege login remains the real control.
/// </summary>
public sealed partial class PostgresPlanAuditor : IStatementAuditor
{
    // The owning extension (if any) comes from pg_depend, so a look-alike function created outside the
    // extension never inherits the extension's exemption.
    private const string VolatileFunctionsSql = """
        SELECT DISTINCT n.nspname, p.proname, e.extname
        FROM pg_catalog.pg_proc p
        JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
        LEFT JOIN pg_catalog.pg_depend d
               ON d.classid = 'pg_catalog.pg_proc'::regclass AND d.objid = p.oid AND d.deptype = 'e'
        LEFT JOIN pg_catalog.pg_extension e ON e.oid = d.refobjid
        WHERE p.proname::text = ANY ($1::text[]) AND p.provolatile = 'v'
        ORDER BY n.nspname, p.proname
        """;

    private const string StatisticsExtension = "pg_stat_statements";

    private const string SystemSchema = "pg_catalog";

    // pg_catalog functions that are volatile only because their result changes, not because they act.
    private static readonly HashSet<string> HarmlessVolatileFunctions = new(StringComparer.Ordinal)
    {
        "random", "random_normal", "clock_timestamp", "timeofday", "gen_random_uuid",
        "pg_lock_status", "pg_blocking_pids", "pg_safe_snapshot_blocking_pids", "pg_stat_get_activity",
        "pg_stat_get_backend_activity", "pg_stat_get_progress_info", "pg_get_backend_memory_contexts",
    };

    // Functions of the statistics extension, wherever it was installed — but only when the extension owns them.
    private static readonly HashSet<string> HarmlessExtensionFunctions = new(StringComparer.Ordinal)
    {
        "pg_stat_statements", "pg_stat_statements_info",
    };

    private readonly IFunctionPolicy _policy;

    public PostgresPlanAuditor(IFunctionPolicy policy) => _policy = policy;

    public async Task AuditAsync(DbCommand command, string sql, CancellationToken cancellationToken)
    {
        command.Parameters.Clear();
        command.CommandText = "EXPLAIN (VERBOSE, FORMAT JSON) " + sql;
        var plan = Convert.ToString(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);

        var planned = plan is null ? [] : FunctionNames(plan);
        var functions = planned.Union(CalledNames(sql), StringComparer.Ordinal).ToArray();
        if (functions.FirstOrDefault(_policy.IsDenied) is { } denied)
        {
            throw new SqlRejectedException($"function '{denied}' is not allowed.");
        }

        if (functions.Length == 0)
        {
            return;
        }

        var volatileFunctions = await command
            .WithPositionalQuery(VolatileFunctionsSql, (object)functions)
            .ReadListAsync(r => (Schema: r.GetString(0), Name: r.GetString(1), Extension: r.IsDBNull(2) ? null : r.GetString(2)), cancellationToken)
            .ConfigureAwait(false);
        var offending = volatileFunctions.FirstOrDefault(f =>
            !(f.Schema == SystemSchema && HarmlessVolatileFunctions.Contains(f.Name))
            && !(f.Extension == StatisticsExtension && HarmlessExtensionFunctions.Contains(f.Name)));
        if (offending.Name is not null)
        {
            throw new SqlRejectedException($"function '{offending.Schema}.{offending.Name}' is volatile (it may have side effects) and is not allowed.");
        }
    }

    /// <summary>Every name the plan shows being called, from "Function Name" and from printed expressions.</summary>
    internal static IReadOnlyCollection<string> FunctionNames(string planJson)
    {
        using var document = JsonDocument.Parse(planJson);
        return Strings(document.RootElement)
            .SelectMany(s => s.Property == "Function Name" ? [s.Value] : CallsIn(s.Value))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Identifiers followed by "(" in the statement itself (quoted names decoded by the lexer).</summary>
    internal static IEnumerable<string> CalledNames(string sql) =>
        SqlTokens.CalledFunctions(SqlLexer.Tokenize(sql, SqlSyntax.PostgreSql))
            .Select(t => t.Kind == SqlTokenKind.Word ? t.Text.ToLowerInvariant() : t.Text);

    // Calls in a printed expression: string literals are dropped first so their text is not mistaken
    // for calls, and quoted names ("my func") are read whole.
    private static IEnumerable<string> CallsIn(string expression) =>
        FunctionCall().Matches(StringLiteral().Replace(expression, "''"))
            .Select(m => m.Groups["quoted"].Success ? m.Groups["quoted"].Value.Replace("\"\"", "\"", StringComparison.Ordinal) : m.Groups["name"].Value);

    private static IEnumerable<(string? Property, string Value)> Strings(JsonElement element, string? property = null)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                yield return (property, element.GetString()!);
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray().SelectMany(e => Strings(e, property)))
                {
                    yield return item;
                }

                break;
            case JsonValueKind.Object:
                foreach (var item in element.EnumerateObject().SelectMany(p => Strings(p.Value, p.Name)))
                {
                    yield return item;
                }

                break;
        }
    }

    [GeneratedRegex(@"(?:""(?<quoted>(?:[^""]|"""")+)""|(?<name>[\p{L}_][\p{L}\p{N}_$]*))\s*\(", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex FunctionCall();

    [GeneratedRegex(@"'(?:[^']|'')*'", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex StringLiteral();
}
