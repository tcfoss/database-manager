using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public class PgObjectRepoTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private const uint BuiltInSchemaId = 11;

    private static readonly string[] s_librarySchemas = ["library_catalog", "library_identity", "library_activity"];

    private readonly PgContextFixture _fixture = fixture;
    private readonly PgContext _context = fixture.Context;

    [Fact]
    public async Task RecordedSchemasReadEveryRecordedRow()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync(s_librarySchemas);
        PgDbRows rows = snapshot.ToRows();

        Assert.Equal(_context.Schemas.Count(), rows.Schemas.Count);
        Assert.Equal(_context.Relations.Count(), rows.Relations.Count);
        Assert.Equal(_context.Columns.Count(), rows.Columns.Count);
        Assert.Equal(_context.DataTypes.Count(), rows.DataTypes.Count);
        Assert.Equal(_context.Constraints.Count(), rows.Constraints.Count);
        Assert.Equal(_context.Indexes.Count(), rows.Indexes.Count);
        Assert.Equal(_context.Routines.Count(), rows.Routines.Count);
        Assert.Equal(_context.Triggers.Count(), rows.Triggers.Count);
        Assert.Equal(_context.RewriteRules.Count(), rows.RewriteRules.Count);
        Assert.Equal(_context.Dependencies.Count(), rows.Dependencies.Count);
        Assert.Equal(_context.ObjectComments.Count(), rows.ObjectComments.Count);
        Assert.Equal(_context.Collations.Count(), rows.Collations.Count);
        Assert.Equal(_context.EnumLabels.Count(), rows.EnumLabels.Count);
        Assert.Equal(_context.Sequences.Count(), rows.Sequences.Count);
        Assert.Equal(_context.ColumnExpressions.Count(), rows.ColumnExpressions.Count);
        Assert.Equal(_context.AccessMethods.Count(), rows.AccessMethods.Count);
        Assert.Equal(_context.RangeTypes.Count(), rows.RangeTypes.Count);
        Assert.Equal(_context.RelationInheritances.Count(), rows.RelationInheritances.Count);
        Assert.Equal(_context.PartitionedTables.Count(), rows.PartitionedTables.Count);
        Assert.Equal(_context.Extensions.Count(), rows.Extensions.Count);
        Assert.Equal(_context.RoutineLanguages.Count(), rows.RoutineLanguages.Count);
        Assert.Equal(_context.Tablespaces.Count(), rows.Tablespaces.Count);
        Assert.Equal(_context.OperatorClasses.Count(), rows.OperatorClasses.Count);
    }

    [Fact]
    public async Task OneSchemaReadsOnlyItsObjects()
    {
        uint identitySchemaId = _fixture.SchemaId("library_identity");
        PgDbSnapshot snapshot = await GetSnapshotAsync(["library_identity"]);
        PgDbRows rows = snapshot.ToRows();
        HashSet<uint> relationIds = [.. rows.Relations.Select(relation => relation.RelationId)];
        HashSet<uint> typeIds = [.. rows.DataTypes
            .Where(type => type.SchemaId == identitySchemaId)
            .Select(type => type.DataTypeId)];
        HashSet<(uint, uint)> scopedObjects =
        [
            .. relationIds.Select(id => (PgSystemTableIds.Relation, id)),
            .. typeIds.Select(id => (PgSystemTableIds.DataType, id)),
            .. rows.Routines.Select(routine => (PgSystemTableIds.Routine, routine.RoutineId)),
            .. rows.Constraints.Select(constraint => (PgSystemTableIds.Constraint, constraint.ConstraintId)),
            .. rows.Collations.Select(collation => (PgSystemTableIds.Collation, collation.CollationId)),
        ];

        Assert.Equal(["library_identity", "pg_catalog"], rows.Schemas.Select(schema => schema.Name).Order());
        Assert.NotEmpty(relationIds);
        Assert.All(rows.Relations, relation => Assert.Equal(identitySchemaId, relation.SchemaId));
        Assert.All(rows.Routines, routine => Assert.Equal(identitySchemaId, routine.SchemaId));
        Assert.All(rows.Constraints, constraint => Assert.Equal(identitySchemaId, constraint.SchemaId));
        Assert.All(rows.Collations, collation => Assert.Contains(
            collation.SchemaId,
            (uint[])[BuiltInSchemaId, identitySchemaId]));
        Assert.All(rows.DataTypes, type => Assert.Contains(type.SchemaId, (uint[])[BuiltInSchemaId, identitySchemaId]));
        Assert.All(rows.OperatorClasses, operatorClass => Assert.Contains(operatorClass.SchemaId, (uint[])[BuiltInSchemaId, identitySchemaId]));
        Assert.All(rows.Columns, column => Assert.Contains(column.RelationId, relationIds));
        Assert.All(rows.Indexes, index => Assert.Contains(index.RelationId, relationIds));
        Assert.All(rows.Triggers, trigger => Assert.Contains(trigger.RelationId, relationIds));
        Assert.All(rows.Sequences, sequence => Assert.Contains(sequence.SequenceId, relationIds));
        Assert.All(rows.ColumnExpressions, expression => Assert.Contains(expression.RelationId, relationIds));
        Assert.All(rows.EnumLabels, label => Assert.Contains(label.DataTypeId, typeIds));
        Assert.All(rows.RangeTypes, range => Assert.Contains(range.DataTypeId, typeIds));
        Assert.All(rows.Dependencies, dependency => Assert.True(
            scopedObjects.Contains((dependency.ObjectClassId, dependency.ObjectId))
            || scopedObjects.Contains((dependency.ReferencedObjectClassId, dependency.ReferencedObjectId))));
        Assert.All(rows.ObjectComments, comment => Assert.Contains((comment.ObjectClassId, comment.ObjectId), scopedObjects));
        Assert.Equal(_context.Extensions.Count(), rows.Extensions.Count);
        Assert.True(rows.Dependencies.Count < _context.Dependencies.Count());
    }

    [Fact]
    public async Task UnknownSchemaReadsOnlyBuiltInLookups()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync(["no_such_schema"]);

        Assert.Equal("pg_catalog", Assert.Single(snapshot.SchemasById.Values).Name);
        Assert.NotEmpty(snapshot.DataTypesById);
        Assert.Empty(snapshot.RelationsById);
        Assert.Empty(snapshot.RoutinesById);
        Assert.Empty(snapshot.DependenciesByObject);
        Assert.Empty(snapshot.ObjectCommentsByObject);
    }

    [Fact]
    public async Task LoadsSupportRoutinesForBaseTypesWithoutManagingExternalRoutines()
    {
        using var fixture = new PgContextFixture();
        PgContext context = fixture.Context;
        uint pgCatalogSchemaId = fixture.SchemaId("pg_catalog");
        uint schemaId = fixture.SchemaId("library_catalog");
        uint[] routineIds = [900_002, 900_003];
        context.DataTypes.Add(new DataTypeEntity
        {
            DataTypeId = 900_001,
            Name = "custom_base",
            SchemaId = schemaId,
            TypeKind = 'b',
            TypeCategory = 'U',
            InputFunctionId = routineIds[0],
            OutputFunctionId = routineIds[1]
        });
        context.Routines.AddRange(routineIds.Select(routineId => new RoutineEntity
        {
            RoutineId = routineId,
            Name = $"support_{routineId}",
            SchemaId = pgCatalogSchemaId,
            InputParameterTypeIds = [],
            BodySource = ""
        }));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        PgDbSnapshot snapshot = await new PgObjectRepo(
            fixture.CreateFactory(),
            new RecordedDeparsedTextRetriever())
            .GetSnapshotAsync(["library_catalog"], TestContext.Current.CancellationToken);
        var excluded = new Dictionary<string, IReadOnlyCollection<string>>
        {
            ["library_catalog"] = Array.Empty<string>()
        };
        var scope = new PgObjectScope(snapshot, excluded);

        Assert.All(routineIds, routineId => Assert.Contains(
            snapshot.RoutinesById.Values,
            routine => routine.RoutineId == routineId));
        Assert.All(routineIds, routineId => Assert.False(
            scope.IsManaged(PgSystemTableIds.Routine, routineId, pgCatalogSchemaId, $"support_{routineId}")));
    }

    [Fact]
    public async Task DeparsingReceivesTheSnapshotContextAndSchemas()
    {
        var deparser = new RecordedDeparsedTextRetriever();
        var repo = new PgObjectRepo(_fixture.CreateFactory(), deparser);

        PgDbSnapshot snapshot = await repo.GetSnapshotAsync(s_librarySchemas, TestContext.Current.CancellationToken);

        Assert.NotNull(deparser.Context);
        Assert.NotSame(_context, deparser.Context);
        Assert.Equal(s_librarySchemas, deparser.Schemas);
        Assert.Equal(PostgresContextTestData.GetDeparsedObjectEntities().Length, snapshot.Deparsed.Objects.Count);
    }

    private async Task<PgDbSnapshot> GetSnapshotAsync(string[] schemas)
    {
        var repo = new PgObjectRepo(_fixture.CreateFactory(), new RecordedDeparsedTextRetriever());
        return await repo.GetSnapshotAsync(schemas, TestContext.Current.CancellationToken);
    }
}
