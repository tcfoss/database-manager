using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgViewBuilderTests : PgDefinitionBuildingTestsBase
{
    [Theory]
    [InlineData("TRUE", true)]
    [InlineData("TRU", true)]
    [InlineData("TR", true)]
    [InlineData("t", true)]
    [InlineData("yes", true)]
    [InlineData("YE", true)]
    [InlineData("y", true)]
    [InlineData("on", true)]
    [InlineData("1", true)]
    [InlineData("false", false)]
    [InlineData("FALS", false)]
    [InlineData("FAL", false)]
    [InlineData("fa", false)]
    [InlineData("F", false)]
    [InlineData("no", false)]
    [InlineData("N", false)]
    [InlineData("OFF", false)]
    [InlineData("of", false)]
    [InlineData("0", false)]
    public void Views_ResolveEveryPostgresBooleanSpellingInQuotedOptions(string text, bool expected)
    {
        PgView view = BuildDefinition($"CREATE VIEW visible WITH (security_barrier = '{text}') AS SELECT 1 AS id", 300)
            .Views.GetEntry("visible");

        Assert.Equal(expected, view.SecurityBarrier);
    }

    [Fact]
    public void Views_ResolveUnquotedWordBooleanOption()
    {
        PgView view = BuildDefinition("CREATE VIEW visible WITH (security_invoker = on) AS SELECT 1 AS id", 300)
            .Views.GetEntry("visible");

        Assert.True(view.SecurityInvoker);
    }

    [Fact]
    public void Views_DeclaredColumnsNameEmptyValuesBodyAsZeroWidth()
    {
        var statement = Assert.IsType<CreateView>(ParseStatement("CREATE VIEW visible (id) AS VALUES (1)"));
        var values = Assert.IsType<SelectBody.ValuesQuery>(statement.Body.Body);
        statement = statement with { Body = statement.Body with { Body = values with { Values = new Values([]) } } };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 301);

        var error = Assert.Throws<DefinitionException.ViewOutputColumnCount>(builder.ToDefinition);
        Assert.Equal(301, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("check_option = 1")]
    [InlineData("check_option")]
    public void Views_RejectNonStringCheckOption(string option)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE VIEW visible WITH ({option}) AS SELECT 1 AS id"), GetSchema(), 302);

        Assert.Throws<DefinitionException.ViewInvalidOptionValue>(builder.ToDefinition);
    }

    [Fact]
    public void Views_RejectUnexpectedSelectItemKind()
    {
        var statement = Assert.IsType<CreateView>(ParseStatement("CREATE VIEW visible AS SELECT 1 AS id"));
        var body = Assert.IsType<SelectBody.SimpleSelectQuery>(statement.Body.Body);
        body = body with { Query = body.Query with { Selections = [new UnknownSelectItem()] } };
        statement = statement with { Body = statement.Body with { Body = body } };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 303);

        var error = Assert.Throws<DefinitionException.ViewSelectUnexpectedItem>(builder.ToDefinition);
        Assert.Equal(303, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void Views_ReportDuplicateSourcelessDeclaredColumnAtTheSelectItem()
    {
        var statement = Assert.IsType<CreateView>(ParseStatement("CREATE VIEW visible (a) AS SELECT 1 AS x, 2 AS y"));
        statement = statement with { Columns = [new Identifier("a"), new Identifier("a")] };
        SimpleSelectItem second = Assert.IsType<SelectBody.SimpleSelectQuery>(statement.Body.Body).Query.Selections[1];
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 304);

        var error = Assert.Throws<DefinitionException.ViewNonUniqueSelectionName>(builder.ToDefinition);
        Assert.Equal(new SourceRef(304, second.Meta.Start!.Value, second.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Fact]
    public void MaterializedViews_RejectOuterSelectInto()
    {
        var statement = Assert.IsType<CreateMaterializedView>(ParseStatement("CREATE MATERIALIZED VIEW summary AS SELECT 1 AS id"));
        statement = statement with
        {
            Body = statement.Body with { SelectInto = new SelectInto.SelectIntoTable(new ObjectName([new Identifier("target")])) }
        };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 305);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
        Assert.Equal(305, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void MaterializedViews_ReportDuplicateSourcelessStorageParameterAtTheStatement()
    {
        var statement = Assert.IsType<CreateMaterializedView>(ParseStatement("CREATE MATERIALIZED VIEW summary AS SELECT 1 AS id"));
        var parameterName = new ObjectName([new Identifier("autovacuum_enabled")]);
        statement = statement with { StorageParameters = [new ObjectNameKvp(parameterName), new ObjectNameKvp(parameterName)] };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 306);

        var error = Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(builder.ToDefinition);
        Assert.Equal(306, error.ObjectSourceRef?.SourceId);
    }

    private sealed record UnknownSelectItem : SimpleSelectItem
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write("unknown");
        }

        public override void FormatSql(SqlTextWriter writer, FormatManager manager)
        {
            ToSql(writer);
        }

        public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
        {
            return [];
        }
    }
}
