using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Providers;
using DbDiagnostics.Core.Safety;
using DbDiagnostics.Sqlite;
using Microsoft.Data.Sqlite;

namespace DbDiagnostics.Tests.Support;

internal static class TestPaths
{
    public static string Samples => Path.Combine(AppContext.BaseDirectory, "samples");

    public static string SampleLogs => Path.Combine(Samples, "logs");

    public static string SqliteDemoScript => Path.Combine(Samples, "sqlite", "demo.sql");
}

/// <summary>A unique scratch directory below the system temp folder, deleted on dispose.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dbdiag-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Write(string relativeName, string content)
    {
        var full = System.IO.Path.Combine(Path, relativeName);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a file still held by the OS is left for the temp cleaner.
        }
    }
}

/// <summary>The demo SQLite database built from samples/sqlite/demo.sql, shared by a test collection.</summary>
public sealed class SqliteDemoDatabase : IDisposable
{
    private readonly TempDirectory _directory = new();

    public SqliteDemoDatabase()
    {
        FilePath = System.IO.Path.Combine(_directory.Path, "demo.db");
        ConnectionString = $"Data Source={FilePath}";
        using (var connection = new SqliteConnection(ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = File.ReadAllText(TestPaths.SqliteDemoScript);
            command.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
    }

    public string FilePath { get; }

    public string ConnectionString { get; }

    public DatabaseOptions Options => new() { Provider = "sqlite", ConnectionString = ConnectionString };

    public SqliteReadOnlySession CreateSession(int timeoutSeconds = 5, int maxRows = 100, SafetyOptions? safety = null) =>
        new(Options, new ExecutionLimits { CommandTimeoutSeconds = timeoutSeconds, MaxRows = maxRows }, DeniedFunctionList.FromOptions(safety ?? new SafetyOptions()));

    public void Dispose() => _directory.Dispose();
}

[CollectionDefinition(Name)]
public sealed class SqliteDemoGroup : ICollectionFixture<SqliteDemoDatabase>
{
    public const string Name = "sqlite-demo";
}
