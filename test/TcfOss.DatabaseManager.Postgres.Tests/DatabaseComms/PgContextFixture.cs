using Microsoft.EntityFrameworkCore;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public sealed class PgContextFixture : IDisposable
{
    private static readonly string[] s_librarySchemas = ["library_catalog", "library_identity", "library_activity"];

    private readonly DbContextOptions<PgContext> _options;

    public PgContext Context { get; }

    public PgContextFixture()
    {
        _options = new DbContextOptionsBuilder<PgContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        Context = new PgContext(_options);
        Context.AddRange(PostgresContextTestData.GetSchemaEntities());
        Context.AddRange(PostgresContextTestData.GetRelationEntities());
        Context.AddRange(PostgresContextTestData.GetColumnEntities());
        Context.AddRange(PostgresContextTestData.GetDataTypeEntities());
        Context.AddRange(PostgresContextTestData.GetConstraintEntities());
        Context.AddRange(PostgresContextTestData.GetIndexEntities());
        Context.AddRange(PostgresContextTestData.GetRoutineEntities());
        Context.AddRange(PostgresContextTestData.GetTriggerEntities());
        Context.AddRange(PostgresContextTestData.GetRewriteRuleEntities());
        Context.AddRange(PostgresContextTestData.GetDependencyEntities());
        Context.AddRange(PostgresContextTestData.GetObjectCommentEntities());
        Context.AddRange(PostgresContextTestData.GetCollationEntities());
        Context.AddRange(PostgresContextTestData.GetEnumLabelEntities());
        Context.AddRange(PostgresContextTestData.GetSequenceEntities());
        Context.AddRange(PostgresContextTestData.GetColumnExpressionEntities());
        Context.AddRange(PostgresContextTestData.GetAccessMethodEntities());
        Context.AddRange(PostgresContextTestData.GetRangeTypeEntities());
        Context.AddRange(PostgresContextTestData.GetRelationInheritanceEntities());
        Context.AddRange(PostgresContextTestData.GetPartitionedTableEntities());
        Context.AddRange(PostgresContextTestData.GetExtensionEntities());
        Context.AddRange(PostgresContextTestData.GetRoutineLanguageEntities());
        Context.AddRange(PostgresContextTestData.GetTablespaceEntities());
        Context.AddRange(PostgresContextTestData.GetOperatorClassEntities());
        Context.AddRange(PostgresContextTestData.GetRoleEntities());
        Context.AddRange(PostgresContextTestData.GetPolicyEntities());
        Context.SaveChanges();
        Context.ChangeTracker.Clear();
    }

    /// <summary>
    /// Finds a recorded schema's OID. Recorded OIDs depend on creation order in the
    /// initialization scripts, so tests look them up instead of hard-coding them.
    /// </summary>
    public uint SchemaId(string name)
    {
        return Context.Schemas.Single(schema => schema.Name == name).SchemaId;
    }

    /// <summary>Finds a recorded object's OID by its system table, schema, and name.</summary>
    public uint ObjectId(uint classId, string schemaName, string name)
    {
        return Assert.Single(ObjectIds(classId, schemaName, name));
    }

    /// <summary>Finds the OIDs of every recorded object with the name, such as routine overloads.</summary>
    public IReadOnlyList<uint> ObjectIds(uint classId, string schemaName, string name)
    {
        uint schemaId = SchemaId(schemaName);
        return classId switch
        {
            PgSystemTableIds.Relation => [.. Context.Relations
                .Where(relation => relation.SchemaId == schemaId && relation.Name == name)
                .Select(relation => relation.RelationId)],
            PgSystemTableIds.Routine => [.. Context.Routines
                .Where(routine => routine.SchemaId == schemaId && routine.Name == name)
                .Select(routine => routine.RoutineId)],
            PgSystemTableIds.DataType => [.. Context.DataTypes
                .Where(type => type.SchemaId == schemaId && type.Name == name)
                .Select(type => type.DataTypeId)],
            _ => throw new ArgumentOutOfRangeException(nameof(classId), classId, null),
        };
    }

    public IDbContextFactory<PgContext> CreateFactory()
    {
        return new TestPgContextFactory(_options);
    }

    public async Task<(PgDbSnapshot Snapshot, PgObjectScope Scope)> GetLibrarySnapshotAndScopeAsync()
    {
        var repo = new PgObjectRepo(CreateFactory(), new RecordedDeparsedTextRetriever());
        PgDbSnapshot snapshot = await repo.GetSnapshotAsync(s_librarySchemas, TestContext.Current.CancellationToken);
        return (snapshot, CreateLibraryScope(snapshot));
    }

    public static PgObjectScope CreateLibraryScope(PgDbSnapshot snapshot)
    {
        return new PgObjectScope(snapshot, s_librarySchemas.ToDictionary(
            schema => schema, _ => (IReadOnlyCollection<string>)[], StringComparer.Ordinal));
    }

    public void Dispose()
    {
        Context.Database.EnsureDeleted();
        Context.Dispose();
    }

    private sealed class TestPgContextFactory(DbContextOptions<PgContext> options) : IDbContextFactory<PgContext>
    {
        private readonly DbContextOptions<PgContext> _options = options;

        public PgContext CreateDbContext()
        {
            return new PgContext(_options);
        }
    }
}
