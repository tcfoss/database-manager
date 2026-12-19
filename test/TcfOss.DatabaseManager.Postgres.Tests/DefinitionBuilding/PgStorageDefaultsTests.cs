using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgStorageDefaultsTests
{
    private static readonly ObjectIdentifier s_parentName = ObjectIdentifier.FromStrings("catalog", "public", "parent");

    [Theory]
    [InlineData(false, "heap")]
    [InlineData(true, null)]
    public void GetTableAccessMethod_ParentWithoutAccessMethod_UsesServerDefaultUnlessPartitioned(bool partitioned, string? expected)
    {
        PgServerDefaults defaults = GetDefaults(tablespace: null);
        var parent = new PgTable(s_parentName, []);

        Assert.Equal(expected, PgStorageDefaults.GetTableAccessMethod(defaults, partitioned, parent)?.Name);
    }

    [Fact]
    public void GetTableStorage_ParentWithStorage_InheritsParentAccessMethodAndTablespace()
    {
        PgServerDefaults defaults = GetDefaults(tablespace: new Identifier("fast"));
        var parent = new PgTable(s_parentName, []) { AccessMethod = new Identifier("columnar"), Tablespace = new Identifier("archive") };

        Assert.Equal("columnar", PgStorageDefaults.GetTableAccessMethod(defaults, false, parent)?.Name);
        Assert.Equal("archive", PgStorageDefaults.GetTableTablespace(defaults, false, parent)?.Name);
    }

    [Theory]
    [InlineData("fast", false, "fast")]
    [InlineData("fast", true, "fast")]
    [InlineData(null, false, "pg_default")]
    [InlineData(null, true, null)]
    public void GetTableTablespace_ParentWithoutTablespace_UsesDefaultTablespace(string? tablespace, bool partitioned, string? expected)
    {
        PgServerDefaults defaults = GetDefaults(tablespace == null ? null : new Identifier(tablespace));
        var parent = new PgTable(s_parentName, []);

        Assert.Equal(expected, PgStorageDefaults.GetTableTablespace(defaults, partitioned, parent)?.Name);
    }

    private static PgServerDefaults GetDefaults(Identifier? tablespace)
    {
        PgServerDefaults defaults = PgTestConfig.GetTestConfig().ServerDefaults;
        return defaults with
        {
            TableAccessMethod = new Identifier("heap"),
            CatalogTablespace = new Identifier("pg_default"),
            Tablespace = tablespace
        };
    }
}
