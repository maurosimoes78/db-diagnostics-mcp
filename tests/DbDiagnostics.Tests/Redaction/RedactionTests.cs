using DbDiagnostics.Core.Execution;
using DbDiagnostics.Core.Redaction;

namespace DbDiagnostics.Tests.Redaction;

public sealed class RedactionTests
{
    private readonly ITextRedactor _redactor = RedactionFactory.CreateTextRedactor(new RedactionOptions());

    [Theory]
    [InlineData("user bob@example.com signed in", "user ***@*** signed in")]
    [InlineData("Host=db;Username=app;Password=s3cr3t;Pooling=true", "Host=db;Username=app;Password=***;Pooling=true")]
    [InlineData("api_key: \"abc123\" sent", "api_key: *** sent")]
    [InlineData("Authorization: Bearer abc.def.ghi", "Authorization: Bearer ***")]
    [InlineData("token eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.sig_part", "token ***")]
    [InlineData("postgres://app:hunter2@db:5432/shop", "postgres://***:***@db:5432/shop")]
    [InlineData("paid with 4111 1111 1111 1111 today", "paid with *** today")]
    [InlineData("{\"id\":1,\"password_hash\":\"pbkdf2$abc\"}", "{\"id\":1,\"password_hash\":***}")]
    [InlineData("client_secret='xyz'", "client_secret=***")]
    public void Masks_sensitive_values_in_text(string input, string expected) =>
        Assert.Equal(expected, _redactor.Redact(input));

    [Theory]
    [InlineData("order 1234567890123 shipped")] // 13 digits that fail the Luhn check
    [InlineData("nothing sensitive here")]
    public void Leaves_ordinary_text_alone(string input) =>
        Assert.Equal(input, _redactor.Redact(input));

    [Theory]
    [InlineData("invalid input syntax for type integer: \"pbkdf2$0001\"", "invalid input syntax for type integer: \"***\"")]
    [InlineData("value \"123456789012\" is out of range for type integer", "value \"***\"")]
    [InlineData("invalid input syntax for type integer: \"ab\"cd\"", "invalid input syntax for type integer: \"***\"")]
    [InlineData("relation \"bob@example.com\" does not exist", "relation \"***\"")]
    [InlineData("syntax error at end of input", "syntax error at end of input")]
    public void Database_errors_lose_everything_they_quote(string message, string expected) =>
        Assert.Equal(expected, DatabaseErrorText.Sanitize(message));

    [Fact]
    public void Applies_additional_patterns()
    {
        var redactor = RedactionFactory.CreateTextRedactor(new RedactionOptions { AdditionalValuePatterns = [@"\bEMP-\d{4}\b"] });

        Assert.Equal("employee *** left", redactor.Redact("employee EMP-1234 left"));
    }

    [Fact]
    public void Disabled_redaction_is_a_no_op()
    {
        var options = new RedactionOptions { Enabled = false };

        Assert.Equal("bob@example.com", RedactionFactory.CreateTextRedactor(options).Redact("bob@example.com"));
        Assert.False(RedactionFactory.CreateColumnPolicy(options).IsSensitive("password"));
    }

    [Theory]
    [InlineData("password", true)]
    [InlineData("password_hash", true)]
    [InlineData("api_key", true)]
    [InlineData("AccessToken", true)]
    [InlineData("name", false)]
    [InlineData("created_at", false)]
    public void Recognises_sensitive_column_names(string column, bool sensitive) =>
        Assert.Equal(sensitive, RedactionFactory.CreateColumnPolicy(new RedactionOptions()).IsSensitive(column));

    [Fact]
    public async Task Redacting_runner_masks_sensitive_columns_and_values()
    {
        var inner = new StubRunner(new QueryResult(
            ["id", "email", "password_hash", "note"],
            [[1, "bob@example.com", "pbkdf2$abc", "call 4111111111111111"], [4111111111111111L, "x", "y", new object?[] { "a@b.co", 1L, 4111111111111111L }]],
            10,
            false));
        var options = new RedactionOptions();
        var runner = new RedactingQueryRunner(inner, RedactionFactory.CreateTextRedactor(options), RedactionFactory.CreateColumnPolicy(options));

        var result = await runner.RunAsync("SELECT 1", null, CancellationToken.None);

        Assert.Equal(new object?[] { 1, "***@***", "***", "call ***" }, result.Rows[0]);
        Assert.Equal("***", result.Rows[1][0]);
        Assert.Equal("***", result.Rows[1][2]);
        Assert.Equal(new object?[] { "***@***", 1L, "***" }, (object?[])result.Rows[1][3]!);
    }

    private sealed class StubRunner(QueryResult result) : IQueryRunner
    {
        public Task<QueryResult> RunAsync(string sql, int? maxRows, CancellationToken cancellationToken) => Task.FromResult(result);
    }
}
