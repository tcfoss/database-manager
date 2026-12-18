using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.Configuration.Attributes;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public class PgTypeMappingTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private static readonly string[] s_schemas = ["library_catalog", "library_identity", "library_activity"];

    private readonly PgContextFixture _fixture = fixture;
    private readonly PgConfig _config = PgTestConfig.GetTestConfig();

    [Fact]
    public async Task MapsDeclaredCollationsAndSkipsCatalogCollations()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await GetSnapshotAndScopeAsync();

        DatabaseObjectDict<PgCollation> collations = new PgCollationMapper(_config, snapshot, scope).Map();

        PgCollation collation = Assert.Single(collations.Values);
        Assert.Equal("catalog_title", collation.Name.Name);
        Assert.Equal("library_catalog", collation.Name.Schema.Name);
        Assert.Equal(PgCollationProvider.Icu, collation.Provider);
        Assert.Equal("und-u-kn", collation.Locale);
        Assert.True(collation.Deterministic);
        Assert.Null(collation.Rules);
    }

    [Fact]
    public async Task MapsEnumsCompositesRangesDomainsAndMultirangeIdentity()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await GetSnapshotAndScopeAsync();
        PgTypeMappingResult result = new PgTypeMapper(_config, snapshot, scope).Map();

        PgCustomType.Enumerated enumeration = Assert.IsType<PgCustomType.Enumerated>(
            result.Types[TypeHandle("library_catalog", "book_format")]);
        Assert.Equal(["hardcover", "paperback", "ebook", "audiobook"], enumeration.Labels);

        PgCustomType.Composite composite = Assert.IsType<PgCustomType.Composite>(
            result.Types[TypeHandle("library_catalog", "imprint")]);
        Assert.Collection(
            composite.Attributes,
            publisher =>
            {
                Assert.Equal("publisher", publisher.Name.Name);
                Assert.IsType<DataType.Text>(publisher.DataType);
                Assert.Equal(
                    ["library_catalog", "catalog_title"],
                    publisher.Collation?.Values.Select(value => value.Name));
            },
            location =>
            {
                Assert.Equal("location", location.Name.Name);
                Assert.IsType<DataType.Text>(location.DataType);
                Assert.Null(location.Collation);
            });

        PgCustomType.Range range = Assert.IsType<PgCustomType.Range>(
            result.Types[TypeHandle("library_activity", "closure_period")]);
        Assert.IsType<PgDataType.PgDate>(range.Subtype);
        Assert.Equal(
            ["library_activity", "closure_periods"],
            range.MultirangeTypeName?.Values.Select(value => value.Name));
        PgTypeIdentity multirangeIdentity = result.Identities[TypeHandle("library_activity", "closure_periods")];
        Assert.Equal(range.Name, multirangeIdentity.Owner);
        Assert.Equal(range.MultirangeTypeName?.Values.Select(value => value.Name),
            ((PgDataType.Custom)multirangeIdentity.DataType).Name.ToObjectName(2).Values.Select(value => value.Name));

        PgCustomType.Domain domain = Assert.IsType<PgCustomType.Domain>(
            result.Types[TypeHandle("library_catalog", "accession_code")]);
        Assert.IsType<DataType.Text>(domain.BaseType);
        PgDomainConstraint.Check check = Assert.IsType<PgDomainConstraint.Check>(Assert.Single(domain.Constraints));
        Assert.Equal("accession_code_nonblank", check.Name?.Name);
        Assert.NotNull(check.NormalizedExpression);

        Assert.Equal(4, result.Types.Count);
    }

    [Fact]
    public async Task MapsExplicitCollationOnlyWhenTheCatalogRecordsAnObjectDependency()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await GetSnapshotAndScopeAsync();
        PgTypeMappingResult result = new PgTypeMapper(_config, snapshot, scope).Map();
        PgCustomType.Domain domain = Assert.IsType<PgCustomType.Domain>(
            result.Types[TypeHandle("library_catalog", "accession_code")]);

        Assert.Null(domain.Collation);
        Assert.Equal(5, result.Identities.Count);
    }

    [Fact]
    public async Task KeepsExplicitCatalogCollationOnCompositeFieldWithoutMappingItAsManaged()
    {
        (PgDbSnapshot snapshot, _) = await GetSnapshotAndScopeAsync();
        uint relationId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_catalog", "imprint");
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Columns =
            [
                .. rows.Columns.Select(column => column.RelationId == relationId && column.ColumnNumber == 1
                    ? new ColumnEntity
                    {
                        RelationId = column.RelationId,
                        Name = column.Name,
                        DataTypeId = column.DataTypeId,
                        ColumnNumber = column.ColumnNumber,
                        TypeModifier = column.TypeModifier,
                        ArrayDimensions = column.ArrayDimensions,
                        StorageMode = column.StorageMode,
                        CompressionMethod = column.CompressionMethod,
                        IsNotNull = column.IsNotNull,
                        IdentityKind = column.IdentityKind,
                        GenerationKind = column.GenerationKind,
                        IsLocal = column.IsLocal,
                        InheritedCount = column.InheritedCount,
                        CollationId = 100
                    }
                    : column)
            ],
            Collations =
            [
                .. rows.Collations,
                new CollationEntity
                {
                    CollationId = 100,
                    Name = "default",
                    SchemaId = _fixture.SchemaId("pg_catalog"),
                    Provider = 'c',
                    IsDeterministic = true
                }
            ],
            Dependencies =
            [
                .. rows.Dependencies.Where(dependency =>
                    dependency.ObjectClassId != PgSystemTableIds.Relation
                    || dependency.ObjectId != relationId
                    || dependency.ObjectSubId != 1
                    || dependency.ReferencedObjectClassId != PgSystemTableIds.Collation),
                new DependencyEntity
                {
                    ObjectClassId = PgSystemTableIds.Relation,
                    ObjectId = relationId,
                    ObjectSubId = 1,
                    ReferencedObjectClassId = PgSystemTableIds.Collation,
                    ReferencedObjectId = 100,
                    DependencyKind = 'n'
                }
            ]
        });
        var excluded = s_schemas.ToDictionary(
            schema => schema,
            _ => (IReadOnlyCollection<string>)[],
            StringComparer.Ordinal);
        var scope = new PgObjectScope(snapshot, excluded);

        PgTypeMappingResult types = new PgTypeMapper(_config, snapshot, scope).Map();
        DatabaseObjectDict<PgCollation> collations = new PgCollationMapper(_config, snapshot, scope).Map();
        PgCustomType.Composite composite = Assert.IsType<PgCustomType.Composite>(
            types.Types[TypeHandle("library_catalog", "imprint")]);

        Assert.Equal(
            ["pg_catalog", "default"],
            composite.Attributes[0].Collation?.Values.Select(value => value.Name));
        Assert.DoesNotContain(collations.Values, collation => collation.Name.Name == "default");
    }

    [Fact]
    public async Task MapsSupportedBaseTypeMetadataAndSupportFunctionSignatures()
    {
        (PgDbSnapshot snapshot, _) = await GetSnapshotAndScopeAsync();
        uint schemaId = _fixture.SchemaId("library_catalog");
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            DataTypes =
            [
                .. rows.DataTypes,
                new DataTypeEntity
                {
                    DataTypeId = 900_001,
                    Name = "custom_base",
                    SchemaId = schemaId,
                    InternalLength = -1,
                    TypeKind = TypeKind.Base,
                    TypeCategory = TypeCategory.UserDefined,
                    IsDefined = true,
                    ArrayDelimiter = ',',
                    InputFunctionId = 900_002,
                    OutputFunctionId = 900_003,
                    Alignment = 'i',
                    StorageMode = 'p'
                }
            ],
            Routines =
            [
                .. rows.Routines,
                new RoutineEntity
                {
                    RoutineId = 900_002,
                    Name = "custom_base_in",
                    SchemaId = schemaId,
                    InputParameterTypeIds = [2275],
                    BodySource = ""
                },
                new RoutineEntity
                {
                    RoutineId = 900_003,
                    Name = "custom_base_out",
                    SchemaId = schemaId,
                    InputParameterTypeIds = [25],
                    BodySource = ""
                }
            ]
        });
        var excluded = s_schemas.ToDictionary(
            schema => schema,
            _ => (IReadOnlyCollection<string>)[],
            StringComparer.Ordinal);
        var scope = new PgObjectScope(snapshot, excluded);

        PgTypeMappingResult result = new PgTypeMapper(_config, snapshot, scope).Map();

        PgCustomType.Base baseType = Assert.IsType<PgCustomType.Base>(
            result.Types[TypeHandle("library_catalog", "custom_base")]);
        Assert.Equal("custom_base_in", baseType.Options.Input.Name.Values[^1].Name);
        Assert.Equal("custom_base_out", baseType.Options.Output.Name.Values[^1].Name);
        Assert.NotNull(baseType.Options.Input.Parameters);
        Assert.NotNull(baseType.Options.Output.Parameters);
        Assert.Equal(new PgInternalTypeLength.Variable(), baseType.Options.InternalLength);
    }

    [Fact]
    public async Task ParsesDomainDefaultFromDeparsedText()
    {
        (PgDbSnapshot snapshot, _) = await GetSnapshotAndScopeAsync();
        DeparsedDomainEntity domainRow = Assert.Single(snapshot.Deparsed.Domains);
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Deparsed = snapshot.Deparsed with
            {
                Domains = [domainRow with { DefaultDefinition = "'prefix'::text" }]
            }
        });
        var excluded = s_schemas.ToDictionary(
            schema => schema,
            _ => (IReadOnlyCollection<string>)[],
            StringComparer.Ordinal);
        var scope = new PgObjectScope(snapshot, excluded);

        PgTypeMappingResult result = new PgTypeMapper(_config, snapshot, scope).Map();

        PgCustomType.Domain domain = Assert.IsType<PgCustomType.Domain>(
            result.Types[TypeHandle("library_catalog", "accession_code")]);
        Assert.Equal("'prefix'::TEXT", domain.Default?.ToSql());
        Assert.NotNull(domain.NormalizedDefault);
    }

    private async Task<(PgDbSnapshot Snapshot, PgObjectScope Scope)> GetSnapshotAndScopeAsync()
    {
        var repo = new PgObjectRepo(_fixture.CreateFactory(), new RecordedDeparsedTextRetriever());
        PgDbSnapshot snapshot = await repo.GetSnapshotAsync(s_schemas, TestContext.Current.CancellationToken);
        var excluded = s_schemas.ToDictionary(
            schema => schema,
            _ => (IReadOnlyCollection<string>)[],
            StringComparer.Ordinal);
        return (snapshot, new PgObjectScope(snapshot, excluded));
    }

    private ObjectIdentifier TypeName(string schema, string name)
    {
        return ObjectIdentifier.FromStrings(_config.CatalogName, schema, name, _config.QuoteStyle);
    }

    private ObjectHandle TypeHandle(string schema, string name)
    {
        return ObjectHandle.Create(TypeName(schema, name), _config.NameHandling, PgNameScopes.Type);
    }
}
