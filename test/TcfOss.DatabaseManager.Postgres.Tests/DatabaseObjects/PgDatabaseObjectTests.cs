using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseObjects;

public class PgDatabaseObjectTests : PgDefinitionBuildingTestsBase
{
    [Theory]
    [InlineData(true, "app.pending")]
    [InlineData(false, "pending")]
    public void ShellTypes_EmitSchemaOnlyWhenRequested(bool includeSchema, string expectedName)
    {
        var shell = new PgCustomType.Shell(ObjectIdentifier.FromStrings("catalog", "app", "pending"));

        Assert.Equal(expectedName, shell.ToCreateStatement(includeSchema, PgTestConfig.GetDifferFormatManager()).Name.ToSql());
    }

    [Fact]
    public void MaterializedViews_AreNotEqualToNullOrDifferentlyNamedViews()
    {
        PgMaterializedView view = Assert.Single(BuildDefinition("CREATE MATERIALIZED VIEW summary AS SELECT 1 AS id")
            .MaterializedViews.Values);

        Assert.False(view.Equals(null));
        Assert.NotEqual(view, view with { Name = ObjectIdentifier.FromStrings("catalog", "public", "other") });
    }

    [Fact]
    public void StoredFunctions_WithoutOwnerHaveNoAlterOwnerStatement()
    {
        PgStoredFunction function = Assert.Single(BuildDefinition("CREATE FUNCTION f() RETURNS INT LANGUAGE sql AS $$ SELECT 1 $$")
            .Functions.Values);

        Assert.Null((function with { Owner = null }).ToAlterOwnerStatement(true));
    }
}
