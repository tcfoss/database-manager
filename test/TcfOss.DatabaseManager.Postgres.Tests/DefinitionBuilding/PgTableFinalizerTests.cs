using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgTableFinalizerTests : PgDefinitionBuildingTestsBase
{
    [Theory]
    [InlineData("INT", "'7'::status")]
    [InlineData("TEXT", "1")]
    [InlineData("BOOLEAN", "1")]
    [InlineData("BOOLEAN", "NOT FALSE")]
    [InlineData("INT", "~5")]
    public void PartitionBounds_LeaveUnverifiableListValuesPending(string type, string bound)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TYPE status AS ENUM ('ready', 'done');
            CREATE TABLE root (id {type}) PARTITION BY LIST (id);
            CREATE TABLE leaf PARTITION OF root FOR VALUES IN ({bound});
            """), GetSchema(), 430);

        var list = Assert.IsType<PgPartitionBounds.List>(builder.ToDefinition().Tables.GetEntry("leaf").PartitionOf!.Bound);
        Assert.Null(Assert.Single(list.NormalizedValues!));
    }

    [Theory]
    [InlineData("public.zero_key()", "CREATE FUNCTION public.zero_key() RETURNS INT IMMUTABLE RETURN 1;", true)]
    [InlineData("other.public.key_for(id)", "", false)]
    public void PartitionKeys_BindOnlyVerifiableFunctionCalls(string call, string function, bool binds)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE FUNCTION public.key_for(INT) RETURNS INT IMMUTABLE RETURN $1;
            {function}
            CREATE TABLE root (id INT) PARTITION BY LIST (({call}));
            """), GetSchema(), 431);

        var key = Assert.Single(builder.ToDefinition().Tables.GetEntry("root").PartitionBy!.KeyBindings);
        if (binds)
        {
            Assert.IsType<DataType.Int>(key?.DataType);
        }
        else
        {
            Assert.Null(key);
        }
    }
}
