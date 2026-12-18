using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework;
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

        Assert.Equal(_context.Schemas.Count(), snapshot.Schemas.Count);
        Assert.Equal(_context.Relations.Count(), snapshot.Relations.Count);
        Assert.Equal(_context.Columns.Count(), snapshot.Columns.Count);
        Assert.Equal(_context.DataTypes.Count(), snapshot.DataTypes.Count);
        Assert.Equal(_context.Constraints.Count(), snapshot.Constraints.Count);
        Assert.Equal(_context.Indexes.Count(), snapshot.Indexes.Count);
        Assert.Equal(_context.Routines.Count(), snapshot.Routines.Count);
        Assert.Equal(_context.Triggers.Count(), snapshot.Triggers.Count);
        Assert.Equal(_context.RewriteRules.Count(), snapshot.RewriteRules.Count);
        Assert.Equal(_context.Dependencies.Count(), snapshot.Dependencies.Count);
        Assert.Equal(_context.ObjectComments.Count(), snapshot.ObjectComments.Count);
        Assert.Equal(_context.Collations.Count(), snapshot.Collations.Count);
        Assert.Equal(_context.EnumLabels.Count(), snapshot.EnumLabels.Count);
        Assert.Equal(_context.Sequences.Count(), snapshot.Sequences.Count);
        Assert.Equal(_context.ColumnExpressions.Count(), snapshot.ColumnExpressions.Count);
        Assert.Equal(_context.AccessMethods.Count(), snapshot.AccessMethods.Count);
        Assert.Equal(_context.RangeTypes.Count(), snapshot.RangeTypes.Count);
        Assert.Equal(_context.RelationInheritances.Count(), snapshot.RelationInheritances.Count);
        Assert.Equal(_context.PartitionedTables.Count(), snapshot.PartitionedTables.Count);
        Assert.Equal(_context.Extensions.Count(), snapshot.Extensions.Count);
        Assert.Equal(_context.RoutineLanguages.Count(), snapshot.RoutineLanguages.Count);
        Assert.Equal(_context.Tablespaces.Count(), snapshot.Tablespaces.Count);
        Assert.Equal(_context.OperatorClasses.Count(), snapshot.OperatorClasses.Count);
    }

    [Fact]
    public async Task OneSchemaReadsOnlyItsObjects()
    {
        uint identitySchemaId = _fixture.SchemaId("library_identity");
        PgDbSnapshot snapshot = await GetSnapshotAsync(["library_identity"]);
        HashSet<uint> relationIds = [.. snapshot.Relations.Select(relation => relation.RelationId)];
        HashSet<uint> typeIds = [.. snapshot.DataTypes
            .Where(type => type.SchemaId == identitySchemaId)
            .Select(type => type.DataTypeId)];
        HashSet<(uint, uint)> scopedObjects =
        [
            .. relationIds.Select(id => (PgSystemTableIds.Relation, id)),
            .. typeIds.Select(id => (PgSystemTableIds.DataType, id)),
            .. snapshot.Routines.Select(routine => (PgSystemTableIds.Routine, routine.RoutineId)),
            .. snapshot.Constraints.Select(constraint => (PgSystemTableIds.Constraint, constraint.ConstraintId)),
            .. snapshot.Collations.Select(collation => (PgSystemTableIds.Collation, collation.CollationId)),
        ];

        Assert.Equal(["library_identity", "pg_catalog"], snapshot.Schemas.Select(schema => schema.Name).Order());
        Assert.NotEmpty(relationIds);
        Assert.All(snapshot.Relations, relation => Assert.Equal(identitySchemaId, relation.SchemaId));
        Assert.All(snapshot.Routines, routine => Assert.Equal(identitySchemaId, routine.SchemaId));
        Assert.All(snapshot.Constraints, constraint => Assert.Equal(identitySchemaId, constraint.SchemaId));
        Assert.All(snapshot.Collations, collation => Assert.Equal(identitySchemaId, collation.SchemaId));
        Assert.All(snapshot.DataTypes, type => Assert.Contains(type.SchemaId, (uint[])[BuiltInSchemaId, identitySchemaId]));
        Assert.All(snapshot.OperatorClasses, operatorClass => Assert.Contains(operatorClass.SchemaId, (uint[])[BuiltInSchemaId, identitySchemaId]));
        Assert.All(snapshot.Columns, column => Assert.Contains(column.RelationId, relationIds));
        Assert.All(snapshot.Indexes, index => Assert.Contains(index.RelationId, relationIds));
        Assert.All(snapshot.Triggers, trigger => Assert.Contains(trigger.RelationId, relationIds));
        Assert.All(snapshot.Sequences, sequence => Assert.Contains(sequence.SequenceId, relationIds));
        Assert.All(snapshot.ColumnExpressions, expression => Assert.Contains(expression.RelationId, relationIds));
        Assert.All(snapshot.EnumLabels, label => Assert.Contains(label.DataTypeId, typeIds));
        Assert.All(snapshot.RangeTypes, range => Assert.Contains(range.DataTypeId, typeIds));
        Assert.All(snapshot.Dependencies, dependency => Assert.True(
            scopedObjects.Contains((dependency.ObjectClassId, dependency.ObjectId))
            || scopedObjects.Contains((dependency.ReferencedObjectClassId, dependency.ReferencedObjectId))));
        Assert.All(snapshot.ObjectComments, comment => Assert.Contains((comment.ObjectClassId, comment.ObjectId), scopedObjects));
        Assert.Equal(_context.Extensions.Count(), snapshot.Extensions.Count);
        Assert.True(snapshot.Dependencies.Count < _context.Dependencies.Count());
    }

    [Fact]
    public async Task UnknownSchemaReadsOnlyBuiltInLookups()
    {
        PgDbSnapshot snapshot = await GetSnapshotAsync(["no_such_schema"]);

        Assert.Equal("pg_catalog", Assert.Single(snapshot.Schemas).Name);
        Assert.NotEmpty(snapshot.DataTypes);
        Assert.Empty(snapshot.Relations);
        Assert.Empty(snapshot.Routines);
        Assert.Empty(snapshot.Dependencies);
        Assert.Empty(snapshot.ObjectComments);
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
