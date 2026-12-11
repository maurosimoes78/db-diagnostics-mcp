using System.Data.Common;

namespace DbDiagnostics.Core.Execution;

/// <summary>
/// A check performed by the engine itself on the exact text about to run, before it runs (Strategy).
/// The SQL guard reasons about text with its own lexer; an auditor asks the database how it parsed
/// the statement, so no lexical trick can make the two disagree.
/// </summary>
public interface IStatementAuditor
{
    /// <exception cref="Safety.SqlRejectedException">The engine's view of the statement is not acceptable.</exception>
    Task AuditAsync(DbCommand command, string sql, CancellationToken cancellationToken);
}

/// <summary>Null Object for engines that enforce the same rules while preparing the statement.</summary>
public sealed class NoStatementAudit : IStatementAuditor
{
    public static readonly NoStatementAudit Instance = new();

    public Task AuditAsync(DbCommand command, string sql, CancellationToken cancellationToken) => Task.CompletedTask;
}
