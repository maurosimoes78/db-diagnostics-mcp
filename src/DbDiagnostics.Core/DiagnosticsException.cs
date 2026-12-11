namespace DbDiagnostics.Core;

/// <summary>
/// Base type for expected, user-facing failures (rejected SQL, unknown table, missing log file).
/// The server surfaces its message to the client; any other exception is treated as internal.
/// </summary>
public class DiagnosticsException : Exception
{
    public DiagnosticsException(string message)
        : base(message)
    {
    }

    public DiagnosticsException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
