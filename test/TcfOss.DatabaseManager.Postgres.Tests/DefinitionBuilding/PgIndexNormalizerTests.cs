using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgIndexNormalizerTests : PgDefinitionBuildingTestsBase
{
    [Fact]
    public void PrimaryKeys_AcceptExplicitBtreeWithoutIndexOptions()
    {
        var table = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT, CONSTRAINT items_pkey PRIMARY KEY (id))"));
        var primaryKey = Assert.IsType<StatementTableConstraint.PrimaryKey>(Assert.Single(table.Constraints));
        var builder = CreateBuilder();

        builder.ProcessStatements([table with { Constraints = [primaryKey with { IndexMethod = BuiltInIndexMethod.Btree, Options = [] }] }],
            GetSchema(), 450);

        Assert.NotNull(builder.ToDefinition().Tables.GetEntry("items").PrimaryKey);
    }

    [Fact]
    public void UniqueConstraints_DoNotTreatCustomMethodsAsUnsupportedBuiltIns()
    {
        var table = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT, CONSTRAINT uq UNIQUE (id))"));
        var unique = Assert.IsType<StatementTableConstraint.UniqueConstraint>(Assert.Single(table.Constraints));
        var builder = CreateBuilder();

        builder.ProcessStatements([table with { Constraints = [unique with { IndexMethod = new IndexMethod.Custom(new Identifier("btree")) }] }],
            GetSchema(), 451);

        Assert.NotNull(builder.ToDefinition().Tables.GetEntry("items"));
    }
}
