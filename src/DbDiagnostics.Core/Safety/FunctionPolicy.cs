namespace DbDiagnostics.Core.Safety;

/// <summary>
/// Decides which functions may not be called. Shared by the text guard, the PostgreSQL plan auditor
/// and the SQLite authorizer, so the three checks always agree (Strategy).
/// </summary>
public interface IFunctionPolicy
{
    bool IsDenied(string functionName);
}

/// <summary>
/// Functions with side effects (sleeping, file access, sequences, locks, remote connections,
/// configuration) and functions that run SQL handed to them as a string, by exact name or by family
/// prefix. A list can never be complete: on PostgreSQL the plan auditor also refuses volatile
/// functions, and revoking EXECUTE from the login remains the real control.
/// </summary>
public sealed class DeniedFunctionList : IFunctionPolicy
{
    public static readonly IReadOnlyCollection<string> DefaultFunctions =
    [
        "pg_sleep", "pg_sleep_for", "pg_sleep_until", "pg_terminate_backend", "pg_cancel_backend",
        "pg_reload_conf", "pg_rotate_logfile", "pg_stat_file", "set_config", "nextval", "setval",
        "pg_notify", "txid_current", "pg_current_xact_id", "pg_switch_wal", "pg_import_system_collations",
        "ts_stat", "ts_rewrite",
        "load_extension", "readfile", "writefile", "edit", "fts3_tokenizer",
    ];

    public static readonly IReadOnlyCollection<string> DefaultPrefixes =
    [
        "dblink", "pg_advisory", "pg_try_advisory", "lo_", "pg_read_", "pg_ls_", "pg_file", "pg_create_",
        "pg_drop_", "pg_replication_", "pg_promote", "pg_logical_", "pg_wal_replay_",
        "query_to_xml", "cursor_to_xml", "table_to_xml", "schema_to_xml", "database_to_xml",
    ];

    private readonly HashSet<string> _functions;
    private readonly string[] _prefixes;

    public DeniedFunctionList(IEnumerable<string> functions, IEnumerable<string>? prefixes = null)
    {
        _functions = new HashSet<string>(functions, StringComparer.OrdinalIgnoreCase);
        _prefixes = (prefixes ?? DefaultPrefixes).ToArray();
    }

    /// <summary>The defaults plus the configured extra functions.</summary>
    public static DeniedFunctionList FromOptions(SafetyOptions options) =>
        new(DefaultFunctions.Concat(options.AdditionalDeniedFunctions));

    public bool IsDenied(string functionName) =>
        _functions.Contains(functionName) || _prefixes.Any(p => functionName.StartsWith(p, StringComparison.OrdinalIgnoreCase));
}
