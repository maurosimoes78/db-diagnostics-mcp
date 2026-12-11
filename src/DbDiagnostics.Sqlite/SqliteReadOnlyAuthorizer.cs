using DbDiagnostics.Core.Safety;
using SQLitePCL;

namespace DbDiagnostics.Sqlite;

/// <summary>
/// sqlite3 authorizer callback that allows only what a read needs. Because SQLite consults it while
/// preparing each statement, a second statement smuggled into the text (COMMIT, ATTACH, PRAGMA,
/// INSERT...) is refused by the engine itself, whatever the SQL guard concluded.
/// </summary>
internal sealed class SqliteReadOnlyAuthorizer
{
    private static readonly HashSet<int> AllowedActions =
    [
        raw.SQLITE_SELECT,
        raw.SQLITE_READ,
        raw.SQLITE_FUNCTION,
        raw.SQLITE_RECURSIVE,
    ];

    // Table-valued pragma functions used for schema inspection; reading them changes nothing.
    private static readonly HashSet<string> ReadablePragmas = new(StringComparer.OrdinalIgnoreCase)
    {
        "table_info", "table_xinfo", "index_list", "index_info", "index_xinfo", "foreign_key_list",
    };

    // The same rule the SQL guard applies, configured extras included; this is the engine-level backup.
    private readonly IFunctionPolicy _deniedFunctions;

    public SqliteReadOnlyAuthorizer(IFunctionPolicy deniedFunctions) => _deniedFunctions = deniedFunctions;

    public int Authorize(object userData, int actionCode, utf8z param0, utf8z param1, utf8z databaseName, utf8z triggerOrView)
    {
        if (actionCode == raw.SQLITE_FUNCTION)
        {
            return _deniedFunctions.IsDenied(param1.utf8_to_string() ?? string.Empty) ? raw.SQLITE_DENY : raw.SQLITE_OK;
        }

        if (AllowedActions.Contains(actionCode))
        {
            return raw.SQLITE_OK;
        }

        // For pragmas param1 is the argument (a table or index name); only read-only pragmas are listed.
        return actionCode == raw.SQLITE_PRAGMA
            && ReadablePragmas.Contains(param0.utf8_to_string() ?? string.Empty)
                ? raw.SQLITE_OK
                : raw.SQLITE_DENY;
    }
}
