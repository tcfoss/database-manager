using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgColumnDefaultsTests
{
    [Fact]
    public void GetCollation_ArrayOfStrings_UsesTheElementDefaultCollation()
    {
        ObjectName? collation = PgColumnDefaults.GetCollation(new PgDataType.Array(new DataType.Text()));

        Assert.Equal(["pg_catalog", "default"], collation?.Values.Select(part => part.Name));
    }

    [Fact]
    public void GetCollation_ArrayOfNonStrings_HasNoCollation()
    {
        Assert.Null(PgColumnDefaults.GetCollation(new PgDataType.Array(new DataType.Int())));
    }
}
