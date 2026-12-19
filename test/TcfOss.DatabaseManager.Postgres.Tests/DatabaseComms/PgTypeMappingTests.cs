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
    private readonly PgContextFixture _fixture = fixture;
    private readonly PgConfig _config = PgTestConfig.GetTestConfig();

    [Fact]
    public async Task MapsDeclaredCollationsAndSkipsCatalogCollations()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();

        DatabaseObjectDict<PgCollation> collations = new PgCollationMapper(_config, snapshot, scope).Map();

        PgCollation collation = Assert.Single(collations.Values);
        Assert.Equal("catalog_title", collation.Name.Name);
        Assert.Equal("library_catalog", collation.Name.Schema.Name);
        Assert.Equal(PgCollationProvider.Icu, collation.Provider);
        Assert.Equal("und-u-kn", collation.Locale);
        Assert.True(collation.Deterministic);
        Assert.Null(collation.Rules);
    }

    [Theory]
    [InlineData('b', "BuiltIn", "und-u-kn", null, null)]
    [InlineData('c', "Libc", null, "C.UTF-8", "en_US.UTF-8")]
    public async Task MapsCollationProviderAndProviderSpecificLocales(
        char providerCode,
        string expectedProvider,
        string? expectedLocale,
        string? expectedLcCollate,
        string? expectedLcCtype)
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        CollationEntity row = snapshot.CollationsById.Values.Single(collation => collation.Name == "catalog_title");
        row.Provider = providerCode;
        row.CollateLocale = "C.UTF-8";
        row.CharacterClassificationLocale = "en_US.UTF-8";

        PgCollation collation = Assert.Single(new PgCollationMapper(_config, snapshot, scope).Map().Values);

        Assert.Equal(expectedProvider, collation.Provider.Kind.ToString());
        Assert.Equal(expectedLocale, collation.Locale);
        Assert.Equal(expectedLcCollate, collation.LcCollate);
        Assert.Equal(expectedLcCtype, collation.LcCtype);
    }

    [Fact]
    public async Task RejectsCollationWithUnsupportedProvider()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        snapshot.CollationsById.Values.Single(collation => collation.Name == "catalog_title").Provider = 'z';

        var exception = Assert.Throws<InvalidOperationException>(
            () => new PgCollationMapper(_config, snapshot, scope).Map());

        Assert.Contains("Unsupported PostgreSQL collation provider 'z' for catalog_title", exception.Message);
    }

    [Fact]
    public async Task MapsEnumsCompositesRangesDomainsAndMultirangeIdentity()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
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
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        PgTypeMappingResult result = new PgTypeMapper(_config, snapshot, scope).Map();
        PgCustomType.Domain domain = Assert.IsType<PgCustomType.Domain>(
            result.Types[TypeHandle("library_catalog", "accession_code")]);

        Assert.Null(domain.Collation);
        Assert.Equal(5, result.Identities.Count);
    }

    [Fact]
    public async Task KeepsExplicitCatalogCollationOnCompositeFieldWithoutMappingItAsManaged()
    {
        (PgDbSnapshot snapshot, _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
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
        PgObjectScope scope = PgContextFixture.CreateLibraryScope(snapshot);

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
        PgDbSnapshot snapshot = await CreateSnapshotWithBaseTypeAsync('i', 'p');
        PgObjectScope scope = PgContextFixture.CreateLibraryScope(snapshot);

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
        (PgDbSnapshot snapshot, _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        DeparsedDomainEntity domainRow = Assert.Single(snapshot.Deparsed.Domains);
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Deparsed = snapshot.Deparsed with
            {
                Domains = [domainRow with { DefaultDefinition = "'prefix'::text" }]
            }
        });
        PgObjectScope scope = PgContextFixture.CreateLibraryScope(snapshot);

        PgTypeMappingResult result = new PgTypeMapper(_config, snapshot, scope).Map();

        PgCustomType.Domain domain = Assert.IsType<PgCustomType.Domain>(
            result.Types[TypeHandle("library_catalog", "accession_code")]);
        Assert.Equal("'prefix'::TEXT", domain.Default?.ToSql());
        Assert.NotNull(domain.NormalizedDefault);
    }

    [Theory]
    [InlineData('c', 'p', "Char", "Plain")]
    [InlineData('s', 'e', "Int2", "External")]
    [InlineData('d', 'x', "Double", "Extended")]
    [InlineData('i', 'm', "Int4", "Main")]
    public async Task MapsBaseTypeAlignmentAndStorageCodes(
        char alignment,
        char storage,
        string expectedAlignment,
        string expectedStorage)
    {
        PgDbSnapshot snapshot = await CreateSnapshotWithBaseTypeAsync(alignment, storage);

        PgTypeMappingResult result = new PgTypeMapper(_config, snapshot, PgContextFixture.CreateLibraryScope(snapshot)).Map();

        PgCustomType.Base baseType = Assert.IsType<PgCustomType.Base>(
            result.Types[TypeHandle("library_catalog", "custom_base")]);
        Assert.Equal(expectedAlignment, baseType.Options.Alignment?.Kind.ToString());
        Assert.Equal(expectedStorage, baseType.Options.Storage?.Kind.ToString());
    }

    [Theory]
    [InlineData(1043, 14, 0, "VARCHAR(10)")]
    [InlineData(1042, 7, 0, "BPCHAR(3)")]
    [InlineData(1560, 12, 0, "BIT(8)")]
    [InlineData(1562, 12, 0, "BIT VARYING(8)")]
    [InlineData(1700, 327686, 0, "NUMERIC(5,2)")]
    [InlineData(1700, 329730, 0, "NUMERIC(5,-2)")]
    [InlineData(1083, 3, 0, "TIME(3)")]
    [InlineData(1266, 3, 0, "TIME(3) WITH TIME ZONE")]
    [InlineData(1114, 3, 0, "TIMESTAMP(3)")]
    [InlineData(1184, 3, 0, "TIMESTAMP(3) WITH TIME ZONE")]
    [InlineData(25, 10, 0, "TEXT")]
    [InlineData(1015, 14, 1, "VARCHAR(10)[]")]
    [InlineData(1009, -1, 2, "TEXT[][]")]
    public async Task ResolvesCompositeFieldTypeModifiersAndArrayDimensions(
        uint dataTypeId,
        int typeModifier,
        short arrayDimensions,
        string expectedSql)
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        ColumnEntity location = GetImprintLocationColumn(snapshot);
        location.DataTypeId = dataTypeId;
        location.TypeModifier = typeModifier;
        location.ArrayDimensions = arrayDimensions;

        PgTypeMappingResult result = new PgTypeMapper(_config, snapshot, scope).Map();

        PgCustomType.Composite composite = Assert.IsType<PgCustomType.Composite>(
            result.Types[TypeHandle("library_catalog", "imprint")]);
        Assert.Equal(expectedSql, composite.Attributes[1].DataType.ToSql());
    }

    [Fact]
    public async Task MapsEnumWithoutLabelsAndCompositeWithoutAttributes()
    {
        (PgDbSnapshot snapshot, _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        uint enumId = _fixture.ObjectId(PgSystemTableIds.DataType, "library_catalog", "book_format");
        uint relationId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_catalog", "imprint");
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            EnumLabels = [.. rows.EnumLabels.Where(label => label.DataTypeId != enumId)],
            Columns = [.. rows.Columns.Where(column => column.RelationId != relationId)]
        });

        PgTypeMappingResult result = new PgTypeMapper(_config, snapshot, PgContextFixture.CreateLibraryScope(snapshot)).Map();

        Assert.Empty(Assert.IsType<PgCustomType.Enumerated>(result.Types[TypeHandle("library_catalog", "book_format")]).Labels);
        Assert.Empty(Assert.IsType<PgCustomType.Composite>(result.Types[TypeHandle("library_catalog", "imprint")]).Attributes);
    }

    [Theory]
    [InlineData(TypeKind.Base, TypeCategory.Array)]
    [InlineData(TypeKind.Multirange, TypeCategory.Range)]
    public async Task RejectsUnsupportedManagedTypeKind(char typeKind, char typeCategory)
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        DataTypeEntity row = snapshot.DataTypesById[
            _fixture.ObjectId(PgSystemTableIds.DataType, "library_catalog", "book_format")];
        row.TypeKind = typeKind;
        row.TypeCategory = typeCategory;

        var exception = Assert.Throws<InvalidOperationException>(
            () => new PgTypeMapper(_config, snapshot, scope).Map());

        Assert.Contains("Unsupported PostgreSQL type kind", exception.Message);
    }

    [Theory]
    [InlineData('z', 'p', "alignment")]
    [InlineData('i', 'z', "storage mode")]
    public async Task RejectsUnsupportedBaseTypeAlignmentOrStorageCode(char alignment, char storage, string expectedOption)
    {
        PgDbSnapshot snapshot = await CreateSnapshotWithBaseTypeAsync(alignment, storage);

        var exception = Assert.Throws<InvalidOperationException>(
            () => new PgTypeMapper(_config, snapshot, PgContextFixture.CreateLibraryScope(snapshot)).Map());

        Assert.Contains($"Unsupported PostgreSQL {expectedOption} 'z'", exception.Message);
    }

    [Fact]
    public async Task RejectsCompositeFieldTypeMissingFromSnapshot()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        GetImprintLocationColumn(snapshot).DataTypeId = 999_999;

        var exception = Assert.Throws<InvalidOperationException>(
            () => new PgTypeMapper(_config, snapshot, scope).Map());

        Assert.Contains("Data type OID 999999 is absent", exception.Message);
    }

    [Fact]
    public async Task RejectsCyclicArrayElementTypeReference()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        snapshot.DataTypesById[1009].ElementTypeId = 1009;
        GetImprintLocationColumn(snapshot).DataTypeId = 1009;

        var exception = Assert.Throws<InvalidOperationException>(
            () => new PgTypeMapper(_config, snapshot, scope).Map());

        Assert.Contains("Cyclic PostgreSQL data type reference at _text", exception.Message);
    }

    [Fact]
    public async Task RejectsRangeWhoseMultirangeTypeIsMissingFromSnapshot()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        uint rangeTypeId = _fixture.ObjectId(PgSystemTableIds.DataType, "library_activity", "closure_period");
        snapshot.RangeTypesByDataTypeId[rangeTypeId].MultirangeTypeId = 999_999;

        var exception = Assert.Throws<InvalidOperationException>(
            () => new PgTypeMapper(_config, snapshot, scope).Map());

        Assert.Contains("Data type OID 999999 is absent", exception.Message);
    }

    private async Task<PgDbSnapshot> CreateSnapshotWithBaseTypeAsync(char alignment, char storage)
    {
        (PgDbSnapshot snapshot, _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        uint schemaId = _fixture.SchemaId("library_catalog");
        PgDbRows rows = snapshot.ToRows();
        return new PgDbSnapshot(rows with
        {
            DataTypes =
            [
                .. rows.DataTypes,
                new DataTypeEntity
                {
                    DataTypeId = 900_001,
                    Name = "custom_base",
                    SchemaId = schemaId,
                    OwnerId = rows.Roles.Single(role => role.Name == "admin").RoleId,
                    InternalLength = -1,
                    TypeKind = TypeKind.Base,
                    TypeCategory = TypeCategory.UserDefined,
                    IsDefined = true,
                    ArrayDelimiter = ',',
                    InputFunctionId = 900_002,
                    OutputFunctionId = 900_003,
                    Alignment = alignment,
                    StorageMode = storage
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
    }

    private ColumnEntity GetImprintLocationColumn(PgDbSnapshot snapshot)
    {
        uint relationId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_catalog", "imprint");
        return snapshot.ColumnsByRelationId[relationId].Single(column => column.Name == "location");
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
