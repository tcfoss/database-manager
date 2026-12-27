using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Core.Tests.DatabaseObjects;

public static class BasicTestObjects
{
    public static SimpleSelect GetSimpleSelectOne(params string[] tableName)
    {
        return new SimpleSelect([new SimpleSelectItem.Wildcard()])
        {
            From = [new TableWithJoins(new TableFactor.Table(new ObjectName([.. tableName.Select(name => new Identifier(name))])))]
        };
    }

    public static TestTrigger GetTrigger(string? rawBodyText = null, params string[]? fromTableName)
    {
        var trigger = new TestTrigger(
            new ObjectIdentifier("mytrigger", new SchemaIdentifier("myschema", new CatalogIdentifier("def"))),
            new ObjectIdentifier("mytable", new SchemaIdentifier("myschema", new CatalogIdentifier("def"))),
            GetSimpleSelectOne(fromTableName ?? ["mytable"])
        )
        {
            RawBodyText = rawBodyText
        };
        return trigger;
    }

    public static TestStoredFunction GetFunction(string? rawBodyText = null, string[]? fromTableName = null)
    {
        var function = new TestStoredFunction(new ObjectIdentifier("myfunction", new SchemaIdentifier("myschema", new CatalogIdentifier("def"))),
            [
                new RoutineParameter.Directed(new Identifier("param1"), new DataType.Int(), RoutineParameterDirection.In),
            ],
            new DataType.Int(),
            GetSimpleSelectOne(fromTableName ?? ["mytable"])
        )
        {
            RawBodyText = rawBodyText
        };
        return function;
    }

    public static TestStoredProcedure GetProcedure(string? rawBodyText = null, string[]? fromTableName = null)
    {
        var procedure = new TestStoredProcedure(new ObjectIdentifier("myprocedure", new SchemaIdentifier("myschema", new CatalogIdentifier("def"))),
            [
                new RoutineParameter.Directed(new Identifier("param1"), new DataType.Int(), RoutineParameterDirection.In),
            ],
            GetSimpleSelectOne(fromTableName ?? ["mytable"])
        )
        {
            RawBodyText = rawBodyText
        };
        return procedure;
    }
}
