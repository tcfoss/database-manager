using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Tests.ParserTests;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;
using Helpers = TcfOss.DatabaseManager.Postgres.Tests.IO.Formatting.Helpers;

namespace TcfOss.DatabaseManager.Postgres.Tests.ParserTests;

public class PgCollationParserTests : ParserTestsBase<PgLexer, PgParser>
{
    [Theory]
    [InlineData("CREATE COLLATION german (PROVIDER = libc, LOCALE = 'de_DE')")]
    [InlineData("CREATE COLLATION IF NOT EXISTS app.german (LC_COLLATE = 'de_DE', LC_CTYPE = \"de_DE\")")]
    [InlineData("CREATE COLLATION ci (PROVIDER = 'icu', LOCALE = 'und-u-ks-level2', DETERMINISTIC = false)")]
    [InlineData("CREATE COLLATION ci (PROVIDER = ICU, LOCALE = und, DETERMINISTIC, RULES = '&a < b', VERSION = 153.120)")]
    [InlineData("CREATE COLLATION c2 (PROVIDER = builtin, LOCALE = C)")]
    [InlineData("CREATE COLLATION german FROM \"de_DE\"")]
    [InlineData("CREATE COLLATION IF NOT EXISTS german FROM pg_catalog.\"de_DE\"")]
    [InlineData("CREATE COLLATION german (FROM = pg_catalog.\"de_DE\")")]
    public void CreateCollation_RoundTripsSqlJsonAndFormatting(string sql)
    {
        var statement = Assert.IsType<CreateCollation>(ParseStatement(sql), exactMatch: false);

        Assert.Equal(sql, statement.ToSql());
        Assert.Equal(statement, ParseStatement(statement.ToSql()));
        Statement[] statements = [statement];
        Assert.Equal(statements, Serialization.FromJson<Statement[]>(Serialization.ToJson(statements)));
        using var formatter = Helpers.CreateFormatter();
        string formatted = formatter.GetFormatted(sql);
        Assert.IsType<CreateCollation>(ParseStatement(formatted), exactMatch: false);
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Fact]
    public void CreateCollation_DecodesOptionValues()
    {
        var statement = Assert.IsType<CreateCollation.Defined>(ParseStatement(
            "CREATE COLLATION ci (Provider = ICU, lc_collate = En_US, lc_ctype = \"De_DE\", Deterministic, rules = E'x\\'y', version = 1.5)"));

        Assert.Collection(statement.Options,
            option => Assert.Equal(PgCollationProvider.Icu, Assert.IsType<PgStatementCollationOption.Provider>(option).Value),
            option => Assert.Equal("en_us", Assert.IsType<PgStatementCollationOption.LcCollate>(option).Text),
            option => Assert.Equal("De_DE", Assert.IsType<PgStatementCollationOption.LcCtype>(option).Text),
            option => Assert.Equal(new PgStatementCollationOption.Deterministic(true) { IsBare = true }, option),
            option => Assert.Equal("x'y", Assert.IsType<PgStatementCollationOption.Rules>(option).Text),
            option => Assert.Equal("1.5", Assert.IsType<PgStatementCollationOption.Version>(option).Text));
    }

    [Fact]
    public void CreateCollation_EmitsConstructedOptionsAsLiterals()
    {
        var statement = new CreateCollation.Defined(new ObjectName([new Identifier("ci")]),
        [
            new PgStatementCollationOption.Provider(PgCollationProvider.Icu),
            new PgStatementCollationOption.Locale("it's"),
            new PgStatementCollationOption.Deterministic(false) { IsBare = true },
        ]);

        Assert.Equal("CREATE COLLATION ci (PROVIDER = icu, LOCALE = 'it''s', DETERMINISTIC = FALSE)", statement.ToSql());
        Assert.Equal("DETERMINISTIC = TRUE", new PgStatementCollationOption.Deterministic(true).ToSql());
        var parsed = Assert.IsType<CreateCollation.Defined>(ParseStatement(statement.ToSql()));
        Assert.Equal("it's", Assert.IsType<PgStatementCollationOption.Locale>(parsed.Options[1]).Text);
    }

    [Fact]
    public void CreateCollation_AcceptsQuotedLowercaseOptionNames()
    {
        var statement = Assert.IsType<CreateCollation.Defined>(ParseStatement("CREATE COLLATION c (\"provider\" = icu, \"locale\" = 'und')"));
        var copy = Assert.IsType<CreateCollation.Copy>(ParseStatement("CREATE COLLATION c (\"from\" = d)"));

        Assert.Collection(statement.Options,
            option => Assert.Equal(PgCollationProvider.Icu, Assert.IsType<PgStatementCollationOption.Provider>(option).Value),
            option => Assert.Equal("und", Assert.IsType<PgStatementCollationOption.Locale>(option).Text));
        Assert.True(copy.UseDefinitionList);
    }

    [Theory]
    [InlineData("CREATE COLLATION c")]
    [InlineData("CREATE COLLATION c (locale)")]
    [InlineData("CREATE COLLATION c (locale = 'a', locale = 'b')")]
    [InlineData("CREATE COLLATION c (LOCALE = 'a', Locale = 'b')")]
    [InlineData("CREATE COLLATION c (\"LOCALE\" = 'a')")]
    [InlineData("CREATE COLLATION c (\"color\" = 'a')")]
    [InlineData("CREATE COLLATION c (color = 'a')")]
    [InlineData("CREATE COLLATION c (locale = 'a', lc_collate = 'b')")]
    [InlineData("CREATE COLLATION c (lc_ctype = 'b', locale = 'a')")]
    [InlineData("CREATE COLLATION c (from = d, locale = 'a')")]
    [InlineData("CREATE COLLATION c (locale = 'a', from = d)")]
    [InlineData("CREATE COLLATION c (provider = oracle)")]
    [InlineData("CREATE COLLATION c (deterministic = maybe)")]
    [InlineData("CREATE COLLATION c FROM d (locale = 'a')")]
    [InlineData("CREATE COLLATION c FROM")]
    [InlineData("CREATE OR REPLACE COLLATION c FROM d")]
    [InlineData("CREATE TEMP COLLATION c FROM d")]
    [InlineData("CREATE UNLOGGED COLLATION c FROM d")]
    public void CreateCollation_RejectsMalformedSyntax(string sql)
    {
        Assert.ThrowsAny<ParseException>(() => ParseStatements(sql));
    }

    [Theory]
    [InlineData("CREATE COLLATION c (LOCALE = 'a', FROM = d)", "FROM", "LOCALE")]
    [InlineData("CREATE COLLATION c (LC_COLLATE = 'a', LOCALE = 'b')", "LOCALE", "LC_COLLATE")]
    [InlineData("CREATE COLLATION c (LC_CTYPE = 'a', LOCALE = 'b')", "LOCALE", "LC_CTYPE")]
    [InlineData("CREATE COLLATION c (LOCALE = 'a', LC_COLLATE = 'b')", "LC_COLLATE", "LOCALE")]
    [InlineData("CREATE COLLATION c (LOCALE = 'a', LC_CTYPE = 'b')", "LC_CTYPE", "LOCALE")]
    public void CreateCollation_RejectsIncompatibleOptionsNamingBoth(string sql, string option, string conflictingOption)
    {
        var exception = Assert.Throws<ParseException.IncompatibleOptions>(() => ParseStatements(sql));

        Assert.Contains($"'{option}' is incompatible with the option '{conflictingOption}'", exception.Message);
    }
}
