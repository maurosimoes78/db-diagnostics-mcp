using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using DbDiagnostics.Core;
using DbDiagnostics.Core.Redaction;
using ModelContextProtocol;

namespace DbDiagnostics.Server.Tools;

/// <summary>JSON shape of tool results: camelCase, nulls omitted, enums as strings.</summary>
internal static class ToolJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };
}

/// <summary>
/// Cross-cutting behaviour shared by every tool: expected failures become MCP errors whose
/// (redacted) message reaches the client; unexpected exceptions keep the SDK's generic message so
/// internals are not leaked.
/// </summary>
public sealed class ToolExecution
{
    private readonly ITextRedactor _redactor;

    public ToolExecution(ITextRedactor redactor) => _redactor = redactor;

    public async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (DiagnosticsException ex)
        {
            throw new McpException(_redactor.Redact(ex.Message), ex);
        }
    }

    public T Run<T>(Func<T> action) => RunAsync(() => Task.FromResult(action())).GetAwaiter().GetResult();
}
