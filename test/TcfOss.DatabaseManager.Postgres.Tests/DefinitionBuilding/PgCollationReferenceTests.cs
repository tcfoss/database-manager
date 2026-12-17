using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.DefinitionMapping;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgCollationReferenceTests : PgDefinitionBuildingTestsBase
{
    [Fact]
    public void CollationReferences_AreRecordedForColumnsDomainsCompositeFieldsRangesAndIndexes()
    {
        var statements = ParseStatements("""
            CREATE COLLATION custom (LOCALE = 'C');
            CREATE TABLE collated (label TEXT COLLATE custom);
            CREATE INDEX collated_idx ON collated ((label COLLATE custom));
            CREATE DOMAIN custom_domain AS TEXT COLLATE custom;
            CREATE TYPE custom_composite AS (label TEXT COLLATE custom);
            CREATE TYPE custom_range AS RANGE (SUBTYPE = TEXT, COLLATION = custom);
            """);

        PgDefinition definition = BuildDefinition(statements);
        PgCollation collation = Assert.Single(definition.Collations.Values);
        ObjectHandle collationHandle = collation.GetHandle(NameHandling.Postgres);
        ReferencedItemsManager context = CreateContext(definition, ObjectNameFilters.Collation);

        PgTable table = Assert.Single(definition.Tables.Values);
        AssertCollectionOfCollationRefs(table.GetReferencedItems(context), collationHandle, 2);
        AssertCollectionOfCollationRefs(
            definition.CustomTypes.Values.Single(type => type.Name.Name == "custom_domain").GetReferencedItems(context),
            collationHandle, 1);
        AssertCollectionOfCollationRefs(
            definition.CustomTypes.Values.Single(type => type.Name.Name == "custom_composite").GetReferencedItems(context),
            collationHandle, 1);
        AssertCollectionOfCollationRefs(
            definition.CustomTypes.Values.Single(type => type.Name.Name == "custom_range").GetReferencedItems(context),
            collationHandle, 1);

        var createCollation = Assert.IsType<CreateCollation.Defined>(statements[0]);
        Assert.Empty(createCollation.GetReferencedItems(CreateContext(definition, ObjectNameFilters.All)));
    }

    [Fact]
    public void CollationReferences_AreRecordedForCollateExpressionsAtCreation()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE COLLATION custom (LOCALE = 'C');
            CREATE VIEW collated_view AS SELECT 'value' COLLATE custom AS value;
            """);
        PgCollation collation = Assert.Single(definition.Collations.Values);
        PgView view = Assert.Single(definition.Views.Values);
        ItemRef reference = Assert.Single(view.GetReferencedItems(CreateContext(definition, ObjectNameFilters.Collation)));

        Assert.Equal(ItemType.Collation, reference.Type);
        Assert.Equal(collation.GetHandle(NameHandling.Postgres), reference.ObjectHandle);
        Assert.Equal(ReferenceBindingTime.Creation, reference.BindingTime);
    }

    [Fact]
    public void CollationReferences_UseTheVisibleSearchPathDeclaration()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE COLLATION public.shared (LOCALE = 'C');
            CREATE COLLATION app.shared (LOCALE = 'POSIX');
            CREATE VIEW public.collated_view AS SELECT 'value' COLLATE shared AS value;
            """);
        PgCollation visible = definition.Collations.Values.Single(collation => collation.Name.Schema.Name == "app");
        PgView view = definition.Views.Values.Single();
        ReferencedItemsManager context = CreateContext(definition, ObjectNameFilters.Collation,
            [new SchemaIdentifier("app", GetSchema().Catalog), GetSchema()]);

        ItemRef reference = Assert.Single(view.GetReferencedItems(context));

        Assert.Equal(visible.GetHandle(NameHandling.Postgres), reference.ObjectHandle);
        Assert.Equal(["app", "shared"],
            ((ItemRef.ObjectNameRef)reference).Name.Values.Select(identifier => identifier.Name));
    }

    [Fact]
    public void CollationReferences_DoNotIncludeSystemProvidedCollations()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE VIEW builtin_collations AS SELECT
                'a' COLLATE "C" AS c,
                'a' COLLATE "POSIX" AS posix,
                'a' COLLATE ucs_basic AS unicode,
                'a' COLLATE "en_US.utf8" AS libc_locale,
                'a' COLLATE "und-x-icu" AS icu_locale,
                'a' COLLATE pg_catalog."external_collation" AS extension_collation;
            """);
        PgView view = Assert.Single(definition.Views.Values);

        Assert.Empty(view.GetReferencedItems(CreateContext(definition, ObjectNameFilters.Collation)));
    }

    [Theory]
    [InlineData("default", true)]
    [InlineData("unicode", true)]
    [InlineData("pg_c_utf8", true)]
    [InlineData("pg_unicode_fast", true)]
    [InlineData("C.UTF-8", true)]
    [InlineData("c.utf8", true)]
    [InlineData("de-X-ICU", true)]
    [InlineData("de_DE", true)]
    [InlineData("deu_DEU", true)]
    [InlineData("sr_RS@latin", true)]
    [InlineData("nounderscore", false)]
    [InlineData("x_DE", false)]
    [InlineData("abcd_DE", false)]
    [InlineData("en_U", false)]
    [InlineData("en_USAX", false)]
    [InlineData("en_U1", false)]
    public void CollationReferences_RecognizeCatalogProvidedLocaleNames(string name, bool catalogProvided)
    {
        PgDefinition definition = BuildDefinition($"""
            CREATE VIEW collated_view AS SELECT 'a' COLLATE "{name}" AS value;
            """);
        PgView view = Assert.Single(definition.Views.Values);

        ItemRef[] references = [.. view.GetReferencedItems(CreateContext(definition, ObjectNameFilters.Collation))];

        if (catalogProvided)
        {
            Assert.Empty(references);
        }
        else
        {
            ItemRef reference = Assert.Single(references);
            Assert.Equal(ItemType.Collation, reference.Type);
            Assert.Null(reference.ObjectHandle);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CollationReferences_RespectConfiguredCatalogPrecedence(bool catalogAfterPublic)
    {
        PgDefinition definition = BuildDefinition("""
            CREATE COLLATION public."C" (LOCALE = 'POSIX');
            CREATE VIEW collated_view AS SELECT 'value' COLLATE "C" AS value;
            """);
        PgView view = Assert.Single(definition.Views.Values);
        var config = PgTestConfig.GetTestConfig(catalogAfterPublic ? [new("public"), new("pg_catalog")] : [new("public")]);
        SchemaIdentifier[] searchPath = [.. config.SearchPath.Select(schema => new SchemaIdentifier(schema.Name, GetSchema().Catalog))];
        ItemRef[] references = [.. view.GetReferencedItems(CreateContext(definition, ObjectNameFilters.Collation, searchPath))];

        if (catalogAfterPublic)
        {
            PgCollation collation = Assert.Single(definition.Collations.Values);
            Assert.Equal(collation.GetHandle(NameHandling.Postgres), Assert.Single(references).ObjectHandle);
        }
        else
        {
            Assert.Empty(references);
        }
    }

    [Fact]
    public void CollationReferences_PreserveUnresolvedPostgresNames()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE VIEW collated_view AS SELECT 'value' COLLATE app.external_collation AS value;
            """);
        PgView view = Assert.Single(definition.Views.Values);
        ItemRef reference = Assert.Single(view.GetReferencedItems(CreateContext(definition, ObjectNameFilters.Collation)));

        Assert.Equal(ItemType.Collation, reference.Type);
        Assert.Equal(["app", "external_collation"], reference.Identifiers.Select(identifier => identifier.Name));
        Assert.Null(reference.ObjectHandle);
    }

    [Fact]
    public void CollationReferences_RespectTheCollationFilter()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE COLLATION custom (LOCALE = 'C');
            CREATE VIEW collated_view AS SELECT 'value' COLLATE custom AS value;
            """);
        PgView view = Assert.Single(definition.Views.Values);

        Assert.Empty(view.GetReferencedItems(CreateContext(definition, ObjectNameFilters.Type)));
        Assert.Single(view.GetReferencedItems(CreateContext(definition, ObjectNameFilters.Collation)));
    }

    [Fact]
    public void CollationReferences_CreateHardDependencyEdges()
    {
        PgDefinition definition = BuildDefinition("""
            CREATE COLLATION custom (LOCALE = 'C');
            CREATE VIEW collated_view AS SELECT 'value' COLLATE custom AS value;
            """);
        PgCollation collation = Assert.Single(definition.Collations.Values);
        PgView view = Assert.Single(definition.Views.Values);
        var resolver = new DependencyResolver(NullLogger.Instance, [GetSchema()]);
        var formatManager = new DifferFormatManager
        {
            QuoteStyle = QuoteStyle.Ansi,
            Formatting = new TcfOss.DatabaseManager.Core.Configuration.DifferFormattingSettings(),
            AttributeDefaults = new TcfOss.DatabaseManager.Core.Configuration.AttributeDefaults()
        };
        Dictionary<ObjectHandle, DbObjectNode> nodeMap = resolver.ConstructNodeMap(
            [view, collation], definition, new PseudoTableSet(GetSchema(), []),
            new PgFunctionNameProvider(), formatManager, NameHandling.Postgres);

        ObjectHandle collationHandle = collation.GetHandle(NameHandling.Postgres);
        ObjectHandle viewHandle = ObjectHandle.Create(view.Name, NameHandling.Postgres);
        DependencyNode dependency = Assert.Single(nodeMap[viewHandle].Dependencies);

        Assert.Equal(collationHandle, dependency.Handle);
        Assert.Equal(ItemType.Collation, dependency.ItemType);
        Assert.Equal(DependencyType.Hard, dependency.DependencyType);
    }

    private static void AssertCollectionOfCollationRefs(IEnumerable<ItemRef> references, ObjectHandle expectedHandle, int count)
    {
        ItemRef[] collationReferences = [.. references];
        Assert.Equal(count, collationReferences.Length);
        Assert.All(collationReferences, reference =>
        {
            Assert.Equal(ItemType.Collation, reference.Type);
            Assert.Equal(expectedHandle, reference.ObjectHandle);
            Assert.Equal(ReferenceBindingTime.Creation, reference.BindingTime);
        });
    }

    private static ReferencedItemsManager CreateContext(PgDefinition definition, ObjectNameFilters filters,
        IReadOnlyList<SchemaIdentifier>? searchPath = null)
    {
        SchemaIdentifier activeSchema = GetSchema();
        return new ReferencedItemsManager
        {
            NameHandling = NameHandling.Postgres,
            ActiveSchema = activeSchema,
            Definition = definition,
            SearchPath = searchPath ?? [.. PgTestConfig.GetTestConfig().SearchPath
                .Select(schema => new SchemaIdentifier(schema.Name, activeSchema.Catalog))],
            Filters = filters
        };
    }
}
