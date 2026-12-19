using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgCollationBuilderTests : PgDefinitionBuildingTestsBase
{
    [Fact]
    public void Collations_ApplyLibcDefaults()
    {
        PgCollation collation = BuildSingle("CREATE COLLATION german (LOCALE = 'de_DE.utf8')");

        Assert.Equal(new PgCollation(collation.Name, PgCollationProvider.Libc, null, "de_DE.utf8", "de_DE.utf8")
        {
            Owner = PgTestConfig.DefaultOwner
        }, collation);
        Assert.Equal("german", collation.Name.Name);
        Assert.True(collation.Deterministic);
        Assert.Null(collation.Version);
    }

    [Theory]
    [InlineData("C.UTF8", "C.UTF-8")]
    [InlineData("PG_UNICODE_FAST", "PG_UNICODE_FAST")]
    public void Collations_CanonicalizeBuiltinLocales(string locale, string expected)
    {
        PgCollation collation = BuildSingle($"CREATE COLLATION fast (PROVIDER = builtin, LOCALE = '{locale}')");

        Assert.Equal(PgCollationProvider.BuiltIn, collation.Provider);
        Assert.Equal(expected, collation.Locale);
        Assert.Null(collation.LcCollate);
        Assert.Null(collation.LcCtype);
    }

    [Theory]
    [InlineData("CREATE COLLATION c1 (LOCALE = 'de_DE')", "CREATE COLLATION \"public\".\"c1\" (PROVIDER = libc, LOCALE = 'de_DE')")]
    [InlineData("CREATE COLLATION c1 (LC_COLLATE = 'de_DE', LC_CTYPE = 'C', VERSION = '2.1')",
        "CREATE COLLATION \"public\".\"c1\" (PROVIDER = libc, LC_COLLATE = 'de_DE', LC_CTYPE = 'C', VERSION = '2.1')")]
    [InlineData("CREATE COLLATION c1 (PROVIDER = icu, LOCALE = 'und-u-ks-level2', DETERMINISTIC = false, RULES = '&a < b')",
        "CREATE COLLATION \"public\".\"c1\" (PROVIDER = icu, DETERMINISTIC = FALSE, LOCALE = 'und-u-ks-level2', RULES = '&a < b')")]
    [InlineData("CREATE COLLATION c1 (PROVIDER = builtin, LOCALE = \"C\")",
        "CREATE COLLATION \"public\".\"c1\" (PROVIDER = builtin, LOCALE = 'C')")]
    public void Collations_RoundTripThroughCreateStatements(string sql, string expected)
    {
        PgCollation collation = BuildSingle(sql);

        string emitted = collation.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql();
        Assert.Equal(expected, emitted);
        Assert.Equal(collation, BuildSingle(emitted));
    }

    [Theory]
    [InlineData("de_DE", null, "LC_COLLATE = 'de_DE'")]
    [InlineData(null, "de_DE", "LC_CTYPE = 'de_DE'")]
    public void Collations_EmitPartialLcOptionsOfConstructedCollations(string? lcCollate, string? lcCtype, string expectedOption)
    {
        var name = new ObjectIdentifier("c1", new SchemaIdentifier("public", new CatalogIdentifier("catalog")));
        var collation = new PgCollation(name, PgCollationProvider.Libc, null, lcCollate, lcCtype);

        string emitted = collation.ToCreateStatement(false, PgTestConfig.GetDifferFormatManager()).ToSql();

        Assert.Equal($"CREATE COLLATION c1 (PROVIDER = libc, {expectedOption})", emitted);
    }

    [Fact]
    public void Collations_UseTheirOwnNameScope()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE shared (id INT);
            CREATE COLLATION shared (LOCALE = 'C');
            """), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();
        PgCollation collation = Assert.Single(definition.Collations.Values);
        ObjectHandle handle = collation.GetHandle(PgTestConfig.GetTestConfig().NameHandling);
        Assert.Equal(ObjectType.Collation, definition.GetObjectType(handle));
        Assert.Equal(ObjectType.Table, definition.GetObjectType(handle with { NameScope = null }));
        Assert.Null(definition.GetObjectType(handle with { Name = "missing" }));
    }

    [Fact]
    public void Collations_RejectDuplicateNames()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE COLLATION german (LOCALE = 'de_DE')"), GetSchema(), 0);
        var duplicate = Assert.IsType<CreateCollation>(ParseStatement("CREATE COLLATION german (LOCALE = 'C')"), exactMatch: false);

        var error = Assert.Throws<SqlSyntaxException.DuplicateObject>(() => builder.ProcessStatements([duplicate], GetSchema(), 1));
        Assert.Equal(new SourceRef(1, duplicate.Meta.Start!.Value, duplicate.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("CREATE COLLATION german FROM \"de-x-icu\"")]
    [InlineData("CREATE COLLATION german (FROM = \"de-x-icu\")")]
    public void Collations_RejectCopies(string sql)
    {
        var builder = CreateBuilder();
        var statement = Assert.IsType<CreateCollation.Copy>(ParseStatement(sql));

        var error = Assert.Throws<DefinitionException.CollationCopy>(() => builder.ProcessStatements([statement], GetSchema(), 1));
        Assert.Contains("\"de-x-icu\"", error.Message);
        Assert.Equal(new SourceRef(1, statement.Meta.Start!.Value, statement.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("LC_COLLATE = 'C'", "LC_CTYPE must be specified for the libc provider")]
    [InlineData("LC_CTYPE = 'C'", "LC_COLLATE must be specified for the libc provider")]
    [InlineData("PROVIDER = icu", "LOCALE must be specified for the icu provider")]
    [InlineData("PROVIDER = builtin", "LOCALE must be specified for the builtin provider")]
    [InlineData("PROVIDER = builtin, LOCALE = C", "'c' is not a locale of the builtin provider")]
    [InlineData("PROVIDER = icu, LC_COLLATE = 'C'", "LC_COLLATE and LC_CTYPE require the libc provider")]
    [InlineData("LOCALE = 'C', DETERMINISTIC = false", "nondeterministic collations require the icu provider")]
    [InlineData("PROVIDER = builtin, LOCALE = 'C', RULES = '&a < b'", "RULES requires the icu provider")]
    public void Collations_RejectInvalidOptionsWithSource(string options, string reason)
    {
        var builder = CreateBuilder();
        var statement = Assert.IsType<CreateCollation.Defined>(ParseStatement($"CREATE COLLATION bad ({options})"));
        builder.ProcessStatements([statement], GetSchema(), 1);

        var error = Assert.Throws<DefinitionException.InvalidCollation>(builder.ToDefinition);
        Assert.Contains(reason, error.Message);
        Assert.Equal(new SourceRef(1, statement.Meta.Start!.Value, statement.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collations_RejectLocaleWithLcOptionsOnSuppliedAsts(bool lcCollate)
    {
        var statement = Assert.IsType<CreateCollation.Defined>(ParseStatement("CREATE COLLATION bad (LOCALE = 'C')"));
        PgStatementCollationOption lcOption = lcCollate
            ? new PgStatementCollationOption.LcCollate("C")
            : new PgStatementCollationOption.LcCtype("C");
        statement = statement with { Options = [.. statement.Options, lcOption] };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 1);

        var error = Assert.Throws<DefinitionException.InvalidCollation>(builder.ToDefinition);
        Assert.Contains("LOCALE cannot be specified together with LC_COLLATE or LC_CTYPE", error.Message);
    }

    [Fact]
    public void Collations_RejectRepeatedOptionsOnSuppliedAsts()
    {
        var statement = Assert.IsType<CreateCollation.Defined>(ParseStatement("CREATE COLLATION bad (LOCALE = 'C')"));
        statement = statement with { Options = [.. statement.Options, new PgStatementCollationOption.Locale("POSIX")] };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 1);

        Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(builder.ToDefinition);
    }

    [Theory]
    [InlineData("ALTER COLLATION german OWNER TO Writer; CREATE COLLATION german (LOCALE = 'de_DE')")]
    [InlineData("CREATE COLLATION german (LOCALE = 'de_DE'); ALTER COLLATION public.german OWNER TO \"writer\"")]
    public void Collations_ApplyDeclaredOwners(string sql)
    {
        PgCollation collation = BuildSingle(sql);

        Assert.Equal(new Identifier("writer"), collation.Owner);
        string emitted = Assert.IsType<PgAlterObjectOwner>(collation.ToAlterOwnerStatement(true)).ToSql();
        Assert.Equal("ALTER COLLATION \"public\".\"german\" OWNER TO writer", emitted);
        Assert.Equal(collation, BuildSingle($"CREATE COLLATION german (LOCALE = 'de_DE'); {emitted}"));
    }

    [Fact]
    public void Collations_RejectOwnersOfUndeclaredCollations()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TYPE german AS ENUM ('a');
            ALTER COLLATION german OWNER TO writer
            """), GetSchema(), 2);

        var error = Assert.Throws<SqlSyntaxException.SelectIdentifierNotFound>(builder.ToDefinition);
        Assert.Equal(2, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void Collations_RejectDuplicateOwners()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE COLLATION german (LOCALE = 'de_DE');
            ALTER COLLATION german OWNER TO writer;
            ALTER COLLATION german OWNER TO reader
            """), GetSchema(), 3);

        var error = Assert.Throws<SqlSyntaxException.DuplicateObject>(builder.ToDefinition);
        Assert.Equal(3, error.ObjectSourceRef?.SourceId);
    }

    private static PgCollation BuildSingle(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);
        return Assert.Single(builder.ToDefinition().Collations.Values);
    }
}
