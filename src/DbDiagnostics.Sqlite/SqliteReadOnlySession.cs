using System.Data.Common;
using DbDiagnostics.Core;
using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Providers;
using DbDiagnostics.Core.Safety;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace DbDiagnostics.Sqlite;

/// <summary>
/// SQLite flavour of <see cref="IReadOnlySession"/>. File databases are opened with Mode=ReadOnly and
/// without pooling, every connection runs with <c>PRAGMA query_only</c>, the work happens inside a
/// transaction that is rolled back, an authorizer lets the engine prepare nothing but reads, a progress
/// handler interrupts the statement once the timeout has elapsed (SQLite has no statement timeout of
/// its own) and the size of any value a statement can build is capped.
/// </summary>
public sealed class SqliteReadOnlySession : IReadOnlySession
{
    private const int ProgressInstructions = 1_000;
    private const int SqliteInterrupt = 9;

    // Largest string or blob a statement may build (randomblob, zeroblob, group_concat...).
    private const int MaxValueLength = 10 * 1024 * 1024;

    private readonly string _connectionString;
    private readonly ExecutionLimits _limits;
    private readonly SqliteReadOnlyAuthorizer _authorizer;

    public SqliteReadOnlySession(DatabaseOptions options, ExecutionLimits limits, IFunctionPolicy deniedFunctions)
    {
        _connectionString = BuildConnectionString(options.ConnectionString);
        _limits = limits;
        _authorizer = new SqliteReadOnlyAuthorizer(deniedFunctions);
    }

    internal static string BuildConnectionString(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new DiagnosticsException("Database:ConnectionString is required (e.g. \"Data Source=app.db\").");
        }

        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (builder.Mode is SqliteOpenMode.ReadWriteCreate or SqliteOpenMode.ReadWrite)
        {
            builder.Mode = SqliteOpenMode.ReadOnly;
        }

        // Every call gets a fresh connection, so no connection state can outlive a request.
        builder.Pooling = false;

        return builder.ToString();
    }

    public async Task<T> RunAsync<T>(Func<DbCommand, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA query_only = ON;";
            await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Deferred: a plain BEGIN takes no write lock, which a read-only connection could not get.
        await using var transaction = connection.BeginTransaction(deferred: true);
        var deadline = DateTime.UtcNow + _limits.CommandTimeout;
        raw.sqlite3_limit(connection.Handle, raw.SQLITE_LIMIT_LENGTH, MaxValueLength);
        raw.sqlite3_progress_handler(
            connection.Handle,
            ProgressInstructions,
            _ => DateTime.UtcNow > deadline || cancellationToken.IsCancellationRequested ? 1 : 0,
            null);
        raw.sqlite3_set_authorizer(connection.Handle, _authorizer.Authorize, null);
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandTimeout = _limits.TimeoutSeconds;
            return await work(command, cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteInterrupt)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new DiagnosticsException(
                $"The query was interrupted after the {_limits.TimeoutSeconds}s timeout.", ex);
        }
        catch (SqliteException ex)
        {
            throw new DiagnosticsException($"SQLite error: {DatabaseErrorText.Sanitize(ex.Message)}", ex);
        }
        finally
        {
            raw.sqlite3_set_authorizer(connection.Handle, (delegate_authorizer?)null, null);
            raw.sqlite3_progress_handler(connection.Handle, 0, null, null);
            transaction.Rollback();
        }
    }
}
