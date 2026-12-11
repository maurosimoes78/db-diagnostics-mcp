using System.Text.Json;
using DbDiagnostics.Tests.Support;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace DbDiagnostics.Tests.Server;

/// <summary>
/// Starts the real server executable over stdio and talks to it with the official MCP client,
/// exactly as an MCP host would.
/// </summary>
[Collection(SqliteDemoGroup.Name)]
public sealed class McpServerEndToEndTests : IAsyncLifetime
{
    private readonly SqliteDemoDatabase _database;
    private McpClient? _client;

    public McpServerEndToEndTests(SqliteDemoDatabase database) => _database = database;

    private McpClient Client => _client ?? throw new InvalidOperationException("Client not started.");

    public async Task InitializeAsync()
    {
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "db-diagnostics",
            Command = "dotnet",
            Arguments =
            [
                Path.Combine(AppContext.BaseDirectory, "db-diagnostics-mcp.dll"),
                "--Database:Provider=sqlite",
                $"--Database:ConnectionString=Data Source={_database.FilePath}",
                $"--Logs:Directory={TestPaths.SampleLogs}",
                "--Limits:MaxRows=3",
            ],
        });
        _client = await McpClient.CreateAsync(transport);
    }

    public async Task DisposeAsync()
    {
        if (_client is not null)
        {
            await _client.DisposeAsync();
        }
    }

    [Fact]
    public async Task Advertises_read_only_tools()
    {
        var tools = await Client.ListToolsAsync();

        Assert.Equal(
            ["describe_table", "explain_query", "list_log_files", "list_tables", "run_select", "search_logs", "suggest_indexes", "tail_log"],
            tools.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(tools, t => Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint == true, t.Name));
        Assert.Equal("db-diagnostics-mcp", Client.ServerInfo?.Name);
    }

    [Fact]
    public async Task Inspects_the_schema()
    {
        var tables = await CallAsync("list_tables", new());
        Assert.Equal(4, tables.GetArrayLength());

        var orders = await CallAsync("describe_table", new() { ["table"] = "orders" });
        Assert.Equal("orders", orders.GetProperty("name").GetString());
        Assert.Equal("customers", orders.GetProperty("foreignKeys")[0].GetProperty("referencedTable").GetString());
    }

    [Fact]
    public async Task Explains_and_suggests_indexes()
    {
        var plan = await CallAsync("explain_query", new() { ["sql"] = "SELECT * FROM orders WHERE status = 'paid'", ["analyze"] = true });
        Assert.True(plan.GetProperty("analyzed").GetBoolean());
        Assert.Contains("SCAN orders", plan.GetProperty("rawPlan").GetString(), StringComparison.Ordinal);

        var advice = await CallAsync("suggest_indexes", new() { ["sql"] = "SELECT * FROM orders WHERE status = 'paid' AND total > 100" });
        var suggestion = advice.GetProperty("suggestions")[0];
        Assert.Equal("CREATE INDEX \"ix_orders_status_total\" ON \"main\".\"orders\" (\"status\", \"total\");", suggestion.GetProperty("createStatement").GetString());
    }

    [Fact]
    public async Task Samples_rows_with_limit_and_redaction()
    {
        var result = await CallAsync("run_select", new() { ["sql"] = "SELECT id, email, password_hash FROM customers ORDER BY id", ["maxRows"] = 50 });

        Assert.True(result.GetProperty("truncated").GetBoolean());
        Assert.Equal(3, result.GetProperty("rows").GetArrayLength());
        var first = result.GetProperty("rows")[0];
        Assert.Equal("***@***", first[1].GetString());
        Assert.Equal("***", first[2].GetString());
    }

    [Fact]
    public async Task Rejects_writes_with_a_clear_error()
    {
        var result = await Client.CallToolAsync("run_select", new Dictionary<string, object?> { ["sql"] = "DELETE FROM orders" });

        Assert.True(result.IsError);
        Assert.Contains("only SELECT statements are allowed", Text(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reads_logs()
    {
        var files = await CallAsync("list_log_files", new());
        Assert.Equal(2, files.GetArrayLength());

        var errors = await CallAsync("search_logs", new() { ["pattern"] = "timeout", ["minLevel"] = "error", ["since"] = "2025-03-10T08:00:00Z" });
        Assert.Equal(2, errors.GetProperty("entries").GetArrayLength());

        var tail = await CallAsync("tail_log", new() { ["file"] = "app.log", ["lines"] = 2 });
        Assert.Equal("FATAL", tail.GetProperty("entries")[1].GetProperty("level").GetString());

        var escape = await Client.CallToolAsync("tail_log", new Dictionary<string, object?> { ["file"] = "../../appsettings.json" });
        Assert.True(escape.IsError);
    }

    private async Task<JsonElement> CallAsync(string tool, Dictionary<string, object?> arguments)
    {
        var result = await Client.CallToolAsync(tool, arguments);
        Assert.False(result.IsError == true, Text(result));
        return JsonDocument.Parse(Text(result)).RootElement.Clone();
    }

    private static string Text(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
}
