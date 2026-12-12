using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.Lexing;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;

namespace TcfOss.DatabaseManager.Core.Tests.Statements;

public class SelectBodyTests
{
    [Theory]
    [InlineData("SELECT *")]
    [InlineData("SELECT t.* FROM t")]
    public void StrictPseudoTable_RejectsWildcards(string sql)
    {
        var query = ParseSelect(sql);

        Assert.Throws<DefinitionException.ViewSelectWildcard>(() => query.ToPseudoTable("view1", null, new SourceRef(1, 0, sql.Length), PseudoTableType.View));
    }

    [Fact]
    public void StrictPseudoTable_RejectsUnnamedExpressionAndDuplicateNames()
    {
        var unnamed = ParseSelect("SELECT 1");
        var duplicate = ParseSelect("SELECT col1, col1");

        Assert.Throws<DefinitionException.ViewSelectUnexpectedItem>(() => unnamed.ToPseudoTable("view1", null, null, PseudoTableType.View));
        Assert.Throws<DefinitionException.ViewNonUniqueSelectionName>(() => duplicate.ToPseudoTable("view1", null, null, PseudoTableType.View));
    }

    [Fact]
    public void RelaxedPseudoTable_InfersOnlyNamedColumns()
    {
        var query = ParseSelect("SELECT col1, t.col2, 1 AS alias1, 2, *");

        var actual = query.ToPseudoTableRelaxed("derived", null, null, PseudoTableType.DerivedTable);

        Assert.Collection(actual.SelectableItems,
            item => Assert.Equal("col1", item),
            item => Assert.Equal("col2", item),
            item => Assert.Equal("alias1", item));
    }

    [Fact]
    public void Nested_DelegatesFormattingReferencesAndPseudoTables()
    {
        Select query = ParseSelect("SELECT col1");
        var wrapper = new SelectBody.Nested(query);
        var context = new ReferencedItemsManager { Filters = ObjectNameFilters.All };

        var pseudoTables = new PseudoTableSet(null, []);
        wrapper.AddTablesToContext(pseudoTables);

        var reference = Assert.Single(wrapper.GetReferencedItems(context));

        Assert.Equal("col1", reference.Identifiers.N());

        var actualItem = Assert.Single(wrapper.ToPseudoTable("derived", null, null, PseudoTableType.DerivedTable).SelectableItems);
        Assert.Equal("col1", actualItem);

        actualItem = Assert.Single(wrapper.ToPseudoTableRelaxed("derived", null, null, PseudoTableType.DerivedTable).SelectableItems);
        Assert.Equal("col1", actualItem);

        using var formatter = CreateFormatter();
        string formatted = formatter.GetFormatted(new Select(wrapper));
        Assert.StartsWith("(", formatted);
        Assert.Contains("SELECT", formatted);
        Assert.EndsWith(");", formatted);
    }

    [Fact]
    public void Nested_RelaxedPseudoTable_DelegatesToInnerSelect()
    {
        Select query = ParseSelect("SELECT col1, t.col2, 1 AS alias1, 2, *");
        var nested = new SelectBody.Nested(query);

        PseudoTable actual = nested.ToPseudoTableRelaxed("derived", null, null, PseudoTableType.DerivedTable);

        Assert.Collection(actual.SelectableItems,
            item => Assert.Equal("col1", item),
            item => Assert.Equal("col2", item),
            item => Assert.Equal("alias1", item));
    }

    [Fact]
    public void Nested_AddTablesToContext_AddsInnerSelectSources()
    {
        Select query = ParseSelect("SELECT * FROM book");
        var nested = new SelectBody.Nested(query);
        var schema = new SchemaIdentifier("library_catalog", new CatalogIdentifier("def"));
        var source = new PseudoTable("book", new ObjectIdentifier("book", schema), ["book_id"], PseudoTableType.Table);
        var context = new PseudoTableSet(schema, [source], [[]]);

        nested.AddTablesToContext(context);

        var selectable = Assert.Single(context.GetSelectableElements("book_id"));
        Assert.Equal("book", selectable.Source);
    }

    [Fact]
    public void Nested_GetReferencedItems_DelegatesToInnerSelect()
    {
        Select query = ParseSelect("SELECT col1 FROM t");
        var nested = new SelectBody.Nested(query);

        List<ItemRef> items = [.. nested.GetReferencedItems(new ReferencedItemsManager { Filters = ObjectNameFilters.All })];

        Assert.Collection(items,
            item => Assert.Equal("t", item.Identifiers.Last().Name),
            item => Assert.Equal("col1", item.Identifiers.Last().Name));
    }

    [Fact]
    public void Nested_FormatSql_WritesParenthesesAroundInnerSelect()
    {
        using var formatter = CreateFormatter();
        var nested = new SelectBody.Nested(ParseSelect("SELECT col1"));

        string actual = formatter.GetFormatted(new Select(nested));

        Assert.StartsWith("(", actual);
        Assert.Contains("SELECT", actual);
        Assert.EndsWith(");", actual);
    }

    [Fact]
    public void SetOperation_PseudoTableNeverTakesNamesFromTheRightSide()
    {
        var operation = new SelectBody.SetOperation(ParseSelect("SELECT 1").Body, SetOperator.Union, ParseSelect("SELECT 2 AS col2").Body);

        Assert.Throws<DefinitionException.ViewSelectUnexpectedItem>(() =>
            operation.ToPseudoTable("derived", null, null, PseudoTableType.DerivedTable));
        Assert.Empty(operation.ToPseudoTableRelaxed("derived", null, null, PseudoTableType.DerivedTable).SelectableItems);
    }

    [Fact]
    public void ValuesBody_ReferencesRowsAndRejectsPseudoTables()
    {
        var body = new SelectBody.ValuesQuery(new Values(
        [
            [new SingleIdentifier(new Identifier("first"))],
            [new SingleIdentifier(new Identifier("second"))],
        ]));

        var items = body.GetReferencedItems(new ReferencedItemsManager { Filters = ObjectNameFilters.All }).ToList();

        Assert.Collection(items,
            item => Assert.Equal("first", item.Identifiers.Last().Name),
            item => Assert.Equal("second", item.Identifiers.Last().Name));
        Assert.Throws<InvalidOperationException>(() => body.ToPseudoTable("derived", null, null, PseudoTableType.DerivedTable));
        Assert.Throws<InvalidOperationException>(() => body.ToPseudoTableRelaxed("derived", null, null, PseudoTableType.DerivedTable));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void SourceRef_CombinesIdentifierSpans(int count)
    {
        SqlValueList<Identifier> identifiers = [.. Enumerable.Range(0, count).Select(index => new Identifier($"name{index}") { Source = new SourceRef(7, index * 10, index * 10 + 5) })];

        var actual = SourceRef.FromIdentifiers(identifiers);

        if (count == 0)
        {
            Assert.Null(actual);
        }
        else
        {
            Assert.Equal(new SourceRef(7, 0, (count - 1) * 10 + 5), actual);
        }
    }

    private static Select ParseSelect(string sql)
    {
        return Assert.IsType<Select>(Assert.Single(new TextParser(new GenericLexer(), new Parser()).ParseText(sql)));
    }

    private static Formatter CreateFormatter()
    {
        var config = new ConfigBase
        {
            Catalog = new CatalogIdentifier("def"),
            ProjectDirectory = Path.GetTempPath(),
            QuoteStyle = QuoteStyle.Ansi,
            ValidationSettings = new ValidationSettings(),
            DatabaseAvailable = false,
        };
        return new Formatter(config, new TextParser(new GenericLexer(), new Parser()), new FunctionNameProvider());
    }
}
