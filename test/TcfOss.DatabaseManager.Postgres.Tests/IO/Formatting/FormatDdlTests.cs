namespace TcfOss.DatabaseManager.Postgres.Tests.IO.Formatting;

public class FormatDdlTests
{
    [Theory]
    [InlineData("CREATE COLLATION app.c1 (provider = icu, locale = 'und-u-ks-level2', deterministic = false)",
        "CREATE COLLATION \"app\".\"c1\" (PROVIDER = icu, LOCALE = 'und-u-ks-level2', DETERMINISTIC = false)")]
    [InlineData("CREATE COLLATION IF NOT EXISTS app.c2 FROM app.c1", "CREATE COLLATION IF NOT EXISTS \"app\".\"c2\" FROM \"app\".\"c1\"")]
    [InlineData("CREATE COLLATION app.c3 (FROM = app.c1)", "CREATE COLLATION \"app\".\"c3\" (FROM = \"app\".\"c1\")")]
    public void Collations_FormatOptionsAndSources(string sql, string expected)
    {
        using var formatter = Helpers.CreateFormatter();

        string actual = formatter.GetFormatted(sql);

        Assert.Equal(expected, actual.TrimEnd(';'));
    }
}
