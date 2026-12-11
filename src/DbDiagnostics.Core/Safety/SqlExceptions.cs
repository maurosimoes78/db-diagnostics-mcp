namespace DbDiagnostics.Core.Safety;

public sealed class SqlSyntaxException : DiagnosticsException
{
    public SqlSyntaxException(string message)
        : base(message)
    {
    }
}

public sealed class SqlRejectedException : DiagnosticsException
{
    public SqlRejectedException(string reason)
        : base($"Query rejected: {reason}")
    {
        Reason = reason;
    }

    public string Reason { get; }
}
