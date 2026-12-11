using System.Data.Common;
using System.Globalization;
using DbDiagnostics.Core;
using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Providers;
using Npgsql;

namespace DbDiagnostics.PostgreSql;

/// <summary>
/// PostgreSQL flavour of <see cref="IReadOnlySession"/>: a read-only transaction, transaction-local
/// <c>statement_timeout</c> and <c>lock_timeout</c>, one statement per command and an unconditional
/// rollback. Any write — including the side effects of EXPLAIN ANALYZE — fails inside it.
/// </summary>
public sealed class PostgresReadOnlySession : IReadOnlySession
{
    private const string QueryCanceled = "57014";
    private const int ClientTimeoutSlackSeconds = 5;
    private const string SqlRewritingSwitch = "Npgsql.EnableSqlRewriting";

    private readonly NpgsqlDataSource _dataSource;
    private readonly ExecutionLimits _limits;

    /// <summary>
    /// With SQL rewriting off, Npgsql sends each command text to the server as one prepared statement,
    /// and PostgreSQL refuses a text that holds more than one ("cannot insert multiple commands into a
    /// prepared statement"). That closes any way of smuggling "; COMMIT; ..." past the SQL guard. It
    /// also means parameters are positional ($1, $2). The switch is process-wide and must be set
    /// before Npgsql is first used.
    /// </summary>
    static PostgresReadOnlySession() => AppContext.SetSwitch(SqlRewritingSwitch, false);

    public PostgresReadOnlySession(DatabaseOptions options, ExecutionLimits limits)
    {
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            throw new DiagnosticsException("Database:ConnectionString is required (e.g. \"Host=localhost;Database=app;Username=readonly\").");
        }

        var builder = new NpgsqlConnectionStringBuilder(options.ConnectionString);
        if (string.IsNullOrEmpty(builder.ApplicationName))
        {
            builder.ApplicationName = "db-diagnostics-mcp";
        }

        // Arrays that hold NULL come back as arrays of nullables (int?[]) instead of failing to read.
        builder.ArrayNullabilityMode = ArrayNullabilityMode.PerInstance;
        _dataSource = NpgsqlDataSource.Create(builder.ConnectionString);
        _limits = limits;
    }

    public async Task<T> RunAsync<T>(Func<DbCommand, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandTimeout = _limits.TimeoutSeconds + ClientTimeoutSlackSeconds;

            command.CommandText = "SET TRANSACTION READ ONLY";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            var timeout = ((int)_limits.CommandTimeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
            await command
                .WithPositionalQuery(
                    "SELECT set_config('statement_timeout', $1, true), set_config('lock_timeout', $1, true), set_config('idle_in_transaction_session_timeout', $2, true), set_config('standard_conforming_strings', 'on', true)",
                    timeout,
                    (2 * (int)_limits.CommandTimeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture))
                .ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            command.Parameters.Clear();

            try
            {
                return await work(command, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (PostgresException ex) when (ex.SqlState == QueryCanceled && !cancellationToken.IsCancellationRequested)
        {
            throw new DiagnosticsException($"The query was cancelled after the {_limits.TimeoutSeconds}s timeout.", ex);
        }
        catch (PostgresException ex)
        {
            throw new DiagnosticsException($"PostgreSQL error {ex.SqlState}: {DatabaseErrorText.Sanitize(ex.MessageText)}", ex);
        }
        catch (NpgsqlException ex) when (ex.InnerException is TimeoutException)
        {
            throw new DiagnosticsException($"The query timed out after {_limits.TimeoutSeconds}s.", ex);
        }
        catch (NpgsqlException ex)
        {
            throw new DiagnosticsException($"Could not talk to PostgreSQL: {DatabaseErrorText.Sanitize(ex.Message)}", ex);
        }
    }
}
