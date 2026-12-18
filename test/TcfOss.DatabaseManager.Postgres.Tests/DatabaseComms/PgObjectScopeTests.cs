using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public class PgObjectScopeTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private const uint BuiltInSchemaId = 11;
    private const uint Int4TypeId = 23;
    private const string CatalogSchema = "library_catalog";
    private const string IdentitySchema = "library_identity";
    private const string ActivitySchema = "library_activity";

    private readonly PgContextFixture _fixture = fixture;

    [Theory]
    [InlineData(PgSystemTableIds.Relation, CatalogSchema, "book")]
    [InlineData(PgSystemTableIds.Relation, CatalogSchema, "idx_active_edition_accession")]
    [InlineData(PgSystemTableIds.Routine, IdentitySchema, "deactivate_stale_users")]
    public async Task DeclaredObjectsAreManaged(uint classId, string schemaName, string name)
    {
        PgObjectScope scope = await CreateScopeAsync(AllSchemas());
        uint objectId = _fixture.ObjectId(classId, schemaName, name);

        Assert.True(scope.IsManaged(classId, objectId, _fixture.SchemaId(schemaName), name));
        Assert.False(scope.IsExtensionMember(classId, objectId));
    }

    [Fact]
    public async Task ExtensionMembersAreExternal()
    {
        PgObjectScope scope = await CreateScopeAsync(AllSchemas());
        uint similarityId = _fixture.ObjectId(PgSystemTableIds.Routine, CatalogSchema, "similarity");

        Assert.True(scope.IsExtensionMember(PgSystemTableIds.Routine, similarityId));
        Assert.False(scope.IsManaged(PgSystemTableIds.Routine, similarityId, _fixture.SchemaId(CatalogSchema), "similarity"));
    }

    [Theory]
    [InlineData(PgSystemTableIds.Routine, ActivitySchema, "closure_period")]
    [InlineData(PgSystemTableIds.Routine, ActivitySchema, "closure_periods")]
    [InlineData(PgSystemTableIds.Relation, CatalogSchema, "book_pkey")]
    [InlineData(PgSystemTableIds.DataType, CatalogSchema, "book")]
    public async Task ImplicitObjectsAreNotManaged(uint classId, string schemaName, string name)
    {
        PgObjectScope scope = await CreateScopeAsync(AllSchemas());
        uint schemaId = _fixture.SchemaId(schemaName);
        IReadOnlyList<uint> objectIds = _fixture.ObjectIds(classId, schemaName, name);

        Assert.NotEmpty(objectIds);
        Assert.All(objectIds, objectId =>
        {
            Assert.False(scope.IsManaged(classId, objectId, schemaId, name));
            Assert.False(scope.IsExtensionMember(classId, objectId));
        });
    }

    [Fact]
    public async Task SystemObjectsAndSchemasAreNotManaged()
    {
        PgObjectScope scope = await CreateScopeAsync(AllSchemas());
        uint bookId = _fixture.ObjectId(PgSystemTableIds.Relation, CatalogSchema, "book");

        Assert.False(scope.IsManaged(PgSystemTableIds.DataType, Int4TypeId, _fixture.SchemaId(CatalogSchema), "int4"));
        Assert.False(scope.IsManaged(PgSystemTableIds.DataType, Int4TypeId, BuiltInSchemaId, "int4"));
        Assert.False(scope.IsManaged(PgSystemTableIds.Relation, bookId, BuiltInSchemaId, "book"));
    }

    [Fact]
    public async Task UnconfiguredSchemasAreNotManaged()
    {
        PgObjectScope scope = await CreateScopeAsync(new Dictionary<string, IReadOnlyCollection<string>>
        {
            [IdentitySchema] = [],
        });
        uint bookId = _fixture.ObjectId(PgSystemTableIds.Relation, CatalogSchema, "book");

        Assert.False(scope.IsManaged(PgSystemTableIds.Relation, bookId, _fixture.SchemaId(CatalogSchema), "book"));
    }

    [Fact]
    public async Task ExcludedNamesAreMatchedExactly()
    {
        Dictionary<string, IReadOnlyCollection<string>> schemas = AllSchemas();
        schemas[CatalogSchema] = ["book", "Book_Edition"];
        PgObjectScope scope = await CreateScopeAsync(schemas);
        uint catalogSchemaId = _fixture.SchemaId(CatalogSchema);
        uint bookId = _fixture.ObjectId(PgSystemTableIds.Relation, CatalogSchema, "book");
        uint editionId = _fixture.ObjectId(PgSystemTableIds.Relation, CatalogSchema, "book_edition");
        uint routineId = _fixture.ObjectId(PgSystemTableIds.Routine, IdentitySchema, "deactivate_stale_users");

        Assert.False(scope.IsManaged(PgSystemTableIds.Relation, bookId, catalogSchemaId, "book"));
        Assert.True(scope.IsManaged(PgSystemTableIds.Relation, editionId, catalogSchemaId, "book_edition"));
        Assert.True(scope.IsManaged(PgSystemTableIds.Routine, routineId, _fixture.SchemaId(IdentitySchema), "book"));
    }

    [Fact]
    public async Task SelectManagedOrdersBySchemaNameThenObjectNameThenOid()
    {
        PgObjectScope scope = await CreateScopeAsync(AllSchemas());
        uint catalogSchemaId = _fixture.SchemaId(CatalogSchema);
        uint similarityId = _fixture.ObjectId(PgSystemTableIds.Routine, CatalogSchema, "similarity");
        // Synthetic OIDs well above the recorded ones; only their relative order matters.
        (uint Id, uint SchemaId, string Name)[] rows =
        [
            (900_001, catalogSchemaId, "z"),
            (900_003, catalogSchemaId, "a"),
            (similarityId, catalogSchemaId, "similarity"),
            (900_002, catalogSchemaId, "a"),
            (900_000, _fixture.SchemaId(ActivitySchema), "b"),
            (900_004, catalogSchemaId, "B"),
        ];

        IReadOnlyList<(uint Id, uint SchemaId, string Name)> managed = scope.SelectManaged(
            rows, PgSystemTableIds.Routine, row => row.Id, row => row.SchemaId, row => row.Name);

        Assert.Equal([900_000U, 900_004U, 900_002U, 900_003U, 900_001U], managed.Select(row => row.Id));
    }

    private static Dictionary<string, IReadOnlyCollection<string>> AllSchemas()
    {
        return new Dictionary<string, IReadOnlyCollection<string>>
        {
            [CatalogSchema] = [],
            [IdentitySchema] = [],
            [ActivitySchema] = [],
        };
    }

    private async Task<PgObjectScope> CreateScopeAsync(IReadOnlyDictionary<string, IReadOnlyCollection<string>> schemas)
    {
        var repo = new PgObjectRepo(_fixture.CreateFactory(), new RecordedDeparsedTextRetriever());
        PgDbSnapshot snapshot = await repo.GetSnapshotAsync([.. schemas.Keys], TestContext.Current.CancellationToken);
        return new PgObjectScope(snapshot, schemas);
    }
}
