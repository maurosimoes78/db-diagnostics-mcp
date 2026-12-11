namespace DbDiagnostics.Core.Execution;

/// <summary>Runs a read-only query and returns a bounded sample of its rows.</summary>
public interface IQueryRunner
{
    Task<QueryResult> RunAsync(string sql, int? maxRows, CancellationToken cancellationToken);
}
