using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Logs;
using DbDiagnostics.Core.Providers;
using DbDiagnostics.Core.Redaction;
using DbDiagnostics.Core.Safety;

namespace DbDiagnostics.Server.Composition;

/// <summary>Root of the configuration tree (appsettings.json, DBDIAG_* variables, command line).</summary>
public sealed class DiagnosticsOptions
{
    public DatabaseOptions Database { get; set; } = new();

    public ExecutionLimits Limits { get; set; } = new();

    public SafetyOptions Safety { get; set; } = new();

    public RedactionOptions Redaction { get; set; } = new();

    public LogOptions Logs { get; set; } = new();
}
