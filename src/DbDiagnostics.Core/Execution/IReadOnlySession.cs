using System.Data.Common;

namespace DbDiagnostics.Core.Execution;

/// <summary>
/// Runs work against the database inside a read-only transaction that is always rolled back,
/// with a server-side timeout. Each engine supplies its own way of enforcing this (Strategy);
/// every component that touches the database goes through it, so the safety net lives in one place.
/// </summary>
public interface IReadOnlySession
{
    Task<T> RunAsync<T>(Func<DbCommand, CancellationToken, Task<T>> work, CancellationToken cancellationToken);
}
