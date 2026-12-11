using DbDiagnostics.Core.Safety;

namespace DbDiagnostics.Tests.Safety;

public sealed class SqlLexerTests
{
    [Fact]
    public void Drops_comments_and_keeps_literals_apart_from_words()
    {
        var tokens = SqlLexer.Tokenize("SELECT 'DROP TABLE x' /* DELETE */ -- UPDATE\n FROM \"Insert\"", SqlSyntax.PostgreSql);

        Assert.Collection(
            tokens,
            t => Assert.True(t.IsWord("SELECT")),
            t => Assert.Equal((SqlTokenKind.StringLiteral, "DROP TABLE x"), (t.Kind, t.Text)),
            t => Assert.True(t.IsWord("FROM")),
            t => Assert.Equal((SqlTokenKind.QuotedIdentifier, "Insert"), (t.Kind, t.Text)));
    }

    [Fact]
    public void Block_comments_nest_in_postgres_but_not_in_sqlite()
    {
        const string sql = "SELECT 1 /* outer /* inner */ still comment DROP */ AS x";

        var postgres = SqlLexer.Tokenize(sql, SqlSyntax.PostgreSql);
        Assert.DoesNotContain(postgres, t => t.IsWord("DROP"));
        Assert.Contains(postgres, t => t.IsWord("AS"));

        Assert.Contains(SqlLexer.Tokenize(sql, SqlSyntax.Sqlite), t => t.IsWord("DROP"));
    }

    [Fact]
    public void Brackets_quote_identifiers_only_in_sqlite()
    {
        Assert.Contains(SqlLexer.Tokenize("SELECT ARRAY['a]'] ; COMMIT", SqlSyntax.PostgreSql), t => t.Kind == SqlTokenKind.Semicolon);
        Assert.Single(SqlLexer.Tokenize("SELECT [weird;name] FROM t", SqlSyntax.Sqlite), t => t.Kind == SqlTokenKind.QuotedIdentifier);
    }

    [Fact]
    public void Escape_and_dollar_strings_exist_only_in_postgres()
    {
        // In SQLite "e" is an ordinary identifier and a backslash is not an escape character.
        Assert.Contains(SqlLexer.Tokenize(@"SELECT e'\' FROM t; COMMIT", SqlSyntax.Sqlite), t => t.Kind == SqlTokenKind.Semicolon);
        Assert.Contains(SqlLexer.Tokenize("SELECT $x FROM t", SqlSyntax.Sqlite), t => t.Kind == SqlTokenKind.Parameter && t.Text == "$x");
    }

    [Fact]
    public void Carriage_return_ends_a_line_comment_only_in_postgres()
    {
        const string sql = "SELECT 1 --\r, pg_sleep(1)";

        Assert.Contains(SqlLexer.Tokenize(sql, SqlSyntax.PostgreSql), t => t.IsWord("pg_sleep"));
        Assert.DoesNotContain(SqlLexer.Tokenize(sql, SqlSyntax.Sqlite), t => t.IsWord("pg_sleep"));
    }

    [Fact]
    public void Non_ascii_characters_belong_to_identifiers_and_dollar_tags()
    {
        // PostgreSQL reads "$\u20ac$$ $\u20ac$" as one string and then sees the call.
        var tokens = SqlLexer.Tokenize("SELECT $\u20ac$$ $\u20ac$, pg_sleep(10) -- $$", SqlSyntax.PostgreSql);
        Assert.Contains(tokens, t => t.IsWord("pg_sleep"));

        Assert.Single(SqlLexer.Tokenize("SELECT caf\u00e9_total", SqlSyntax.Sqlite), t => t.IsWord("caf\u00e9_total"));
    }

    [Theory]
    [InlineData("SELECT 'it''s'", "it's")]
    [InlineData(@"SELECT E'a\'b'", "a'b")]
    [InlineData("SELECT $$DELETE FROM t$$", "DELETE FROM t")]
    [InlineData("SELECT $fn$ body $fn$", " body ")]
    public void Reads_postgres_string_literal_forms(string sql, string expected)
    {
        var literal = Assert.Single(SqlLexer.Tokenize(sql, SqlSyntax.PostgreSql), t => t.Kind == SqlTokenKind.StringLiteral);
        Assert.Equal(expected, literal.Text);
    }

    [Fact]
    public void Postgres_has_positional_parameters_and_operators_where_sqlite_has_named_ones()
    {
        var postgres = SqlLexer.Tokenize("SELECT x::text, @abs_value, $1", SqlSyntax.PostgreSql);
        Assert.Contains(postgres, t => t.IsWord("text"));
        Assert.Contains(postgres, t => t.IsWord("abs_value"));
        Assert.Contains(postgres, t => t.Kind == SqlTokenKind.Parameter && t.Text == "$1");

        var sqlite = SqlLexer.Tokenize("SELECT :name, @id, $v", SqlSyntax.Sqlite);
        Assert.Equal([":name", "@id", "$v"], sqlite.Where(t => t.Kind == SqlTokenKind.Parameter).Select(t => t.Text));
    }

    [Theory]
    [InlineData("SELECT 'unterminated")]
    [InlineData("SELECT 1 /* never closed")]
    [InlineData("SELECT $$ open")]
    public void Rejects_unterminated_postgres_constructs(string sql) =>
        Assert.Throws<SqlSyntaxException>(() => SqlLexer.Tokenize(sql, SqlSyntax.PostgreSql));

    [Theory]
    [InlineData("SELECT [col")]
    [InlineData("SELECT 1 /* never closed")]
    public void Rejects_unterminated_sqlite_constructs(string sql) =>
        Assert.Throws<SqlSyntaxException>(() => SqlLexer.Tokenize(sql, SqlSyntax.Sqlite));
}
