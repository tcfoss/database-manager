using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.Configuration.Attributes;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgOperatorClassResolverTests : PgDefinitionBuildingTestsBase
{
    private static readonly PgOperatorClassCatalog.SchemaQualifiedName s_int4 = new("pg_catalog", "int4");

    [Theory]
    [InlineData("INT", "anyelement", true)]
    [InlineData("INT", "anycompatible", true)]
    [InlineData("INT[]", "anyarray", true)]
    [InlineData("INT", "anycompatiblenonarray", true)]
    [InlineData("amount_range", "anyrange", true)]
    [InlineData("amount_range", "anycompatiblerange", true)]
    [InlineData("INT", "anyrange", false)]
    [InlineData("INT", "anymultirange", false)]
    [InlineData("pair", "record", true)]
    public void ExplicitPolymorphicClasses_MatchCompatibleKeyTypes(string columnType, string inputType, bool matches)
    {
        var catalog = new PgOperatorClassCatalog(
            [new("btree", new("public", "poly_ops"), new("pg_catalog", inputType), false)], [], [], []);

        ObjectName? resolved = ResolveKeyClass(catalog, $"""
            CREATE TYPE amount_range AS RANGE (SUBTYPE = INT);
            CREATE TYPE pair AS (first INT, second INT);
            CREATE TABLE root (id {columnType}) PARTITION BY LIST (id public.poly_ops)
            """);

        Assert.Equal(matches ? ["public", "poly_ops"] : null, resolved?.Values.Select(part => part.Name).ToArray());
    }

    [Fact]
    public void ExplicitClassOutsideTheCatalogSchema_RequiresABinaryCast()
    {
        var catalog = new PgOperatorClassCatalog(
            [new("btree", new("public", "other_ops"), new("public", "anyelement"), false)], [], [], []);

        Assert.Null(ResolveKeyClass(catalog, "CREATE TABLE root (id INT) PARTITION BY LIST (id public.other_ops)"));
    }

    [Fact]
    public void DefaultClasses_LeaveMultiplePreferredBinaryCompatibleCandidatesUnresolved()
    {
        var first = new PgOperatorClassCatalog.SchemaQualifiedName("public", "first_target");
        var second = new PgOperatorClassCatalog.SchemaQualifiedName("public", "second_target");
        var catalog = new PgOperatorClassCatalog(
            [
                new("btree", new("public", "first_ops"), first, true),
                new("btree", new("public", "second_ops"), second, true)
            ],
            [
                new(s_int4, TypeKind.Base, 'N', false),
                new(first, TypeKind.Base, 'N', true),
                new(second, TypeKind.Base, 'N', true)
            ],
            [new(s_int4, first), new(s_int4, second)], []);

        Assert.Null(ResolveKeyClass(catalog, "CREATE TABLE root (id INT) PARTITION BY LIST (id)"));
    }

    [Fact]
    public void DeclaredBaseTypes_ResolveTheirExactExplicitClass()
    {
        var widget = new PgOperatorClassCatalog.SchemaQualifiedName("public", "widget");
        var catalog = new PgOperatorClassCatalog([new("btree", new("public", "widget_ops"), widget, false)], [], [], []);

        ObjectName? resolved = ResolveKeyClass(catalog, """
            CREATE FUNCTION widget_in(CSTRING) RETURNS widget LANGUAGE C AS 'opaque';
            CREATE FUNCTION widget_out(widget) RETURNS CSTRING LANGUAGE C AS 'opaque';
            CREATE TYPE widget (INPUT = widget_in, OUTPUT = widget_out);
            CREATE TABLE root (id widget) PARTITION BY LIST (id public.widget_ops)
            """);

        Assert.Equal(["public", "widget_ops"], resolved?.Values.Select(part => part.Name));
    }

    private static ObjectName? ResolveKeyClass(PgOperatorClassCatalog catalog, string sql)
    {
        PgConfig config = PgTestConfig.GetTestConfig();
        config = config with { ServerDefaults = config.ServerDefaults with { OperatorClasses = catalog } };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 400);
        return Assert.Single(builder.ToDefinition().Tables.GetEntry("root").PartitionBy!.KeyBindings)!.OperatorClass;
    }
}
