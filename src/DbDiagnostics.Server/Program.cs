using System.Reflection;
using DbDiagnostics.Server.Composition;
using DbDiagnostics.Server.Tools;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

// No implicit configuration sources: only the ones below, so the documented precedence is the whole story.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    DisableDefaults = true,
    ContentRootPath = AppContext.BaseDirectory,
});

// Precedence (lowest to highest): appsettings.json, --config file, DBDIAG_* variables, command line.
builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true, reloadOnChange: false);
if (ConfigFileArgument(args) is { } configFile)
{
    builder.Configuration.AddJsonFile(Path.GetFullPath(configFile), optional: false, reloadOnChange: false);
}

builder.Configuration.AddEnvironmentVariables("DBDIAG_");
builder.Configuration.AddCommandLine(args);

// stdout carries the MCP protocol, so every log line goes to stderr.
builder.Logging.AddConfiguration(builder.Configuration.GetSection("Logging"));
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services.AddDbDiagnostics(builder.Configuration);
builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new Implementation
        {
            Name = "db-diagnostics-mcp",
            Version = typeof(DatabaseTools).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0",
        };
        options.ServerInstructions =
            "Read-only diagnostics for a SQL database and an application log directory. " +
            "Start with list_tables / describe_table, use explain_query or suggest_indexes on slow SELECT statements, " +
            "and list_log_files / tail_log / search_logs to correlate with application errors.";
    })
    .WithStdioServerTransport()
    .WithToolsFromAssembly(typeof(DatabaseTools).Assembly, ToolJson.Options);

await builder.Build().RunAsync().ConfigureAwait(false);

// "--config <path>", "--config=<path>" or the DBDIAG_CONFIG variable.
static string? ConfigFileArgument(string[] args)
{
    for (var i = 0; i < args.Length; i++)
    {
        if (args[i] == "--config")
        {
            return i + 1 < args.Length ? args[i + 1] : throw new ArgumentException("--config needs a file path.");
        }

        if (args[i].StartsWith("--config=", StringComparison.Ordinal))
        {
            return args[i]["--config=".Length..];
        }
    }

    return Environment.GetEnvironmentVariable("DBDIAG_CONFIG");
}
