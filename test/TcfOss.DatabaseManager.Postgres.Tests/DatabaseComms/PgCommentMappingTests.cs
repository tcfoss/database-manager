using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DataStructures.ValueCollections;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public class PgCommentMappingTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private readonly PgContextFixture _fixture = fixture;
    private readonly PgConfig _config = PgTestConfig.GetTestConfig();

    [Fact]
    public async Task MapsObjectAndColumnCommentsFromCatalogIdentities()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();

        ValueDict<PgCommentTarget, string> comments = new PgCommentMapper(_config, snapshot, scope).Map();

        Assert.Equal(6, comments.Count);

        KeyValuePair<PgCommentTarget, string> typeComment = Assert.Single(
            comments, comment => comment.Value == "Formats available for a catalog edition.");
        PgCommentTarget.DatabaseObject typeTarget = Assert.IsType<PgCommentTarget.DatabaseObject>(typeComment.Key);
        Assert.Equal(PgCommentObjectType.Type, typeTarget.ObjectType);
        Assert.Equal("book_format", typeTarget.Name.Name);

        KeyValuePair<PgCommentTarget, string> tableComment = Assert.Single(
            comments, comment => comment.Value == "Physical and digital editions of a catalog title.");
        PgCommentTarget.DatabaseObject tableTarget = Assert.IsType<PgCommentTarget.DatabaseObject>(tableComment.Key);
        Assert.Equal(PgCommentObjectType.Table, tableTarget.ObjectType);
        Assert.Equal("book_edition", tableTarget.Name.Name);

        KeyValuePair<PgCommentTarget, string> columnComment = Assert.Single(
            comments, comment => comment.Value == "Date the edition left circulation; null while it circulates.");
        PgCommentTarget.Column columnTarget = Assert.IsType<PgCommentTarget.Column>(columnComment.Key);
        Assert.Equal("book_edition", columnTarget.Table.Name);
        Assert.Equal("retired_on", columnTarget.Name.Name);

        KeyValuePair<PgCommentTarget, string> generatedColumnComment = Assert.Single(
            comments, comment => comment.Value == "If null, the book is available to loan but cannot be deleted until fees are paid.");
        PgCommentTarget.Column generatedColumnTarget = Assert.IsType<PgCommentTarget.Column>(generatedColumnComment.Key);
        Assert.Equal("really_active", generatedColumnTarget.Name.Name);

        KeyValuePair<PgCommentTarget, string> routineComment = Assert.Single(
            comments, comment => comment.Value == "Trigram similarity used to rank approximate catalog searches.");
        PgCommentTarget.Routine routineTarget = Assert.IsType<PgCommentTarget.Routine>(routineComment.Key);
        Assert.Equal(PgCommentObjectType.Function, routineTarget.ObjectType);
        Assert.Equal("title_similarity", routineTarget.Name.Name);
        Assert.Equal(["TEXT", "TEXT"], routineTarget.ArgumentTypes.Select(type => type.ToSql()));
    }

    [Fact]
    public async Task ReadsAndMapsTriggerComments()
    {
        using var fixture = new PgContextFixture();
        TriggerEntity trigger = fixture.Context.Triggers.Single(
            item => item.Name == "tr_active_rental_after_insert");
        fixture.Context.ObjectComments.Add(new ObjectCommentEntity
        {
            ObjectId = trigger.TriggerId,
            ObjectClassId = PgSystemTableIds.Trigger,
            ObjectSubId = 0,
            Comment = "audits active rental inserts"
        });
        await fixture.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        (PgDbSnapshot snapshot, PgObjectScope scope) = await fixture.GetLibrarySnapshotAndScopeAsync();
        ValueDict<PgCommentTarget, string> comments = new PgCommentMapper(_config, snapshot, scope).Map();

        KeyValuePair<PgCommentTarget, string> mappedComment = Assert.Single(
            comments, comment => comment.Value == "audits active rental inserts");
        PgCommentTarget.Trigger target = Assert.IsType<PgCommentTarget.Trigger>(mappedComment.Key);
        Assert.Equal("active_rental", target.Table.Name);
        Assert.Equal(trigger.Name, target.Name.Name);
    }

    [Fact]
    public async Task MapsCommentsOnViewsSequencesIndexesAndProcedures()
    {
        (PgDbSnapshot originalSnapshot, PgObjectScope originalScope) =
            await _fixture.GetLibrarySnapshotAndScopeAsync();
        RelationEntity view = originalSnapshot.RelationsById.Values.Single(
            relation => relation.RelationKind == RelationKind.View
                && originalScope.IsManaged(
                    PgSystemTableIds.Relation, relation.RelationId, relation.SchemaId, relation.Name));
        RelationEntity sequence = originalSnapshot.RelationsById.Values.Single(
            relation => relation.Name == "accession_number");
        RelationEntity index = originalSnapshot.RelationsById.Values.Single(
            relation => relation.Name == "idx_active_edition_accession");
        RoutineEntity procedure = originalSnapshot.RoutinesById.Values.Single(
            routine => routine.RoutineKind == 'p');
        PgDbRows rows = originalSnapshot.ToRows();
        PgDbSnapshot snapshot = new(rows with
        {
            ObjectComments =
            [
                .. rows.ObjectComments,
                new ObjectCommentEntity
                {
                    ObjectId = view.RelationId,
                    ObjectClassId = PgSystemTableIds.Relation,
                    ObjectSubId = 0,
                    Comment = "view comment"
                },
                new ObjectCommentEntity
                {
                    ObjectId = sequence.RelationId,
                    ObjectClassId = PgSystemTableIds.Relation,
                    ObjectSubId = 0,
                    Comment = "sequence comment"
                },
                new ObjectCommentEntity
                {
                    ObjectId = index.RelationId,
                    ObjectClassId = PgSystemTableIds.Relation,
                    ObjectSubId = 0,
                    Comment = "index comment"
                },
                new ObjectCommentEntity
                {
                    ObjectId = procedure.RoutineId,
                    ObjectClassId = PgSystemTableIds.Routine,
                    ObjectSubId = 0,
                    Comment = "procedure comment"
                }
            ]
        });
        PgObjectScope scope = PgContextFixture.CreateLibraryScope(snapshot);

        ValueDict<PgCommentTarget, string> comments = new PgCommentMapper(_config, snapshot, scope).Map();

        AssertDatabaseObjectComment(view.Name, PgCommentObjectType.View, "view comment");
        AssertDatabaseObjectComment(sequence.Name, PgCommentObjectType.Sequence, "sequence comment");
        AssertDatabaseObjectComment(index.Name, PgCommentObjectType.Index, "index comment");
        KeyValuePair<PgCommentTarget, string> procedureComment = Assert.Single(
            comments, comment => comment.Value == "procedure comment");
        PgCommentTarget.Routine procedureTarget = Assert.IsType<PgCommentTarget.Routine>(procedureComment.Key);
        Assert.Equal(PgCommentObjectType.Procedure, procedureTarget.ObjectType);
        Assert.Equal(procedure.Name, procedureTarget.Name.Name);

        void AssertDatabaseObjectComment(string name, PgCommentObjectType type, string text)
        {
            KeyValuePair<PgCommentTarget, string> comment = Assert.Single(comments, item => item.Value == text);
            PgCommentTarget.DatabaseObject target = Assert.IsType<PgCommentTarget.DatabaseObject>(comment.Key);
            Assert.Equal(type, target.ObjectType);
            Assert.Equal(name, target.Name.Name);
        }
    }
    [Fact]
    public async Task MapsCommentOnMaterializedView()
    {
        (PgDbSnapshot snapshot, PgObjectScope _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        uint relationId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_activity", "book_rental_totals");

        ValueDict<PgCommentTarget, string> comments = MapWithComment(snapshot, PgSystemTableIds.Relation, relationId, 0);

        PgCommentTarget.DatabaseObject target = Assert.IsType<PgCommentTarget.DatabaseObject>(
            Assert.Single(comments, comment => comment.Value == AddedComment).Key);
        Assert.Equal(PgCommentObjectType.MaterializedView, target.ObjectType);
        Assert.Equal("book_rental_totals", target.Name.Name);
        Assert.Equal("COMMENT ON MATERIALIZED VIEW \"library_activity\".\"book_rental_totals\" IS NULL",
            new CommentOn(target.ToStatementTarget(), new Value.Null()).ToSql());
    }

    [Theory]
    [InlineData("library_activity", "branch_closure", '\0', "TABLE")]
    [InlineData("library_catalog", "idx_active_edition_accession", RelationKind.PartitionedIndex, "INDEX")]
    [InlineData("library_catalog", "book", 'f', null)]
    public async Task MapsRelationCommentByRelationKind(string schema, string relation, char kindOverride, string? expected)
    {
        (PgDbSnapshot snapshot, PgObjectScope _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        uint relationId = _fixture.ObjectId(PgSystemTableIds.Relation, schema, relation);
        if (kindOverride != '\0')
        {
            snapshot.RelationsById[relationId].RelationKind = kindOverride;
        }

        ValueDict<PgCommentTarget, string> comments = MapWithComment(snapshot, PgSystemTableIds.Relation, relationId, 0);

        if (expected == null)
        {
            Assert.DoesNotContain(comments, comment => comment.Value == AddedComment);
        }
        else
        {
            PgCommentTarget.DatabaseObject target = Assert.IsType<PgCommentTarget.DatabaseObject>(
                Assert.Single(comments, comment => comment.Value == AddedComment).Key);
            Assert.Equal(PgCommentObjectType.Parse(expected), target.ObjectType);
            Assert.Equal(relation, target.Name.Name);
        }
    }

    [Theory]
    [InlineData("library_catalog", "imprint", "publisher")]
    [InlineData("library_activity", "book_rental_totals", "book_id")]
    [InlineData("library_activity", "branch_closure", "branch_name")]
    [InlineData("library_activity", "available_books", "book_id")]
    public async Task MapsColumnCommentsOnCompositeTypesViewsAndPartitionedTables(string schema, string relation, string column)
    {
        (PgDbSnapshot snapshot, PgObjectScope _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        uint relationId = _fixture.ObjectId(PgSystemTableIds.Relation, schema, relation);

        ValueDict<PgCommentTarget, string> comments = MapWithComment(snapshot, PgSystemTableIds.Relation, relationId, 1);

        PgCommentTarget.Column target = Assert.IsType<PgCommentTarget.Column>(
            Assert.Single(comments, comment => comment.Value == AddedComment).Key);
        Assert.Equal(relation, target.Table.Name);
        Assert.Equal(column, target.Name.Name);
    }

    [Fact]
    public async Task MapsCommentOnTableRowTypeAsTypeComment()
    {
        (PgDbSnapshot snapshot, PgObjectScope _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        RelationEntity book = snapshot.RelationsById[
            _fixture.ObjectId(PgSystemTableIds.Relation, "library_catalog", "book")];

        ValueDict<PgCommentTarget, string> comments = MapWithComment(snapshot, PgSystemTableIds.DataType, book.RowTypeId, 0);

        PgCommentTarget.DatabaseObject target = Assert.IsType<PgCommentTarget.DatabaseObject>(
            Assert.Single(comments, comment => comment.Value == AddedComment).Key);
        Assert.Equal(PgCommentObjectType.Type, target.ObjectType);
        Assert.Equal("book", target.Name.Name);
    }

    [Theory]
    [InlineData("constraint index")]
    [InlineData("constraint index column")]
    [InlineData("materialized view row type")]
    [InlineData("array type")]
    [InlineData("type attribute")]
    [InlineData("aggregate")]
    [InlineData("partition trigger clone")]
    [InlineData("constraint")]
    public async Task IgnoresCommentsWithoutManagedCommentTarget(string target)
    {
        (PgDbSnapshot snapshot, PgObjectScope _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        uint indexId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_catalog", "book_edition_pkey");
        uint materializedViewId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_activity", "book_rental_totals");
        RoutineEntity routine = snapshot.RoutinesById[
            _fixture.ObjectId(PgSystemTableIds.Routine, "library_catalog", "title_similarity")];
        TriggerEntity trigger = snapshot.TriggersById.Values.Single(item => item.Name == "tr_active_rental_after_insert");
        (uint classId, uint objectId, int subId) = target switch
        {
            "constraint index" => (PgSystemTableIds.Relation, indexId, 0),
            "constraint index column" => (PgSystemTableIds.Relation, indexId, 1),
            "materialized view row type" => (PgSystemTableIds.DataType, snapshot.RelationsById[materializedViewId].RowTypeId, 0),
            "array type" => (PgSystemTableIds.DataType, _fixture.ObjectId(PgSystemTableIds.DataType, "library_catalog", "_book_format"), 0),
            "type attribute" => (PgSystemTableIds.DataType, _fixture.ObjectId(PgSystemTableIds.DataType, "library_catalog", "imprint"), 1),
            "aggregate" => (PgSystemTableIds.Routine, routine.RoutineId, 0),
            "partition trigger clone" => (PgSystemTableIds.Trigger, trigger.TriggerId, 0),
            "constraint" => (PgSystemTableIds.Constraint, snapshot.ConstraintsByRelationId.Values
                .SelectMany(rows => rows).Single(row => row.Name == "book_edition_pkey").ConstraintId, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(target), target, null)
        };
        routine.RoutineKind = 'a';
        trigger.ParentTriggerId = trigger.TriggerId + 1;

        ValueDict<PgCommentTarget, string> comments = MapWithComment(snapshot, classId, objectId, subId);

        Assert.DoesNotContain(comments, comment => comment.Value == AddedComment);
    }

    [Fact]
    public async Task IgnoresCommentsOnExcludedObjects()
    {
        (PgDbSnapshot snapshot, PgObjectScope _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        var scope = new PgObjectScope(snapshot, new Dictionary<string, IReadOnlyCollection<string>>
        {
            ["library_catalog"] = ["book_format", "book_edition", "imprint", "title_similarity"],
            ["library_identity"] = [],
            ["library_activity"] = []
        });
        uint imprintId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_catalog", "imprint");
        PgDbRows rows = snapshot.ToRows();
        PgDbSnapshot commented = new(rows with
        {
            ObjectComments =
            [
                .. rows.ObjectComments,
                new ObjectCommentEntity
                {
                    ObjectId = imprintId,
                    ObjectClassId = PgSystemTableIds.Relation,
                    ObjectSubId = 1,
                    Comment = AddedComment
                }
            ]
        });

        ValueDict<PgCommentTarget, string> comments = new PgCommentMapper(_config, commented, scope).Map();

        Assert.Equal(
            [
                "Fake foreign key to allow active_rental to be deleted",
                "If null, the book is available to loan but cannot be deleted until fees are paid."
            ],
            comments.Values.Order(StringComparer.Ordinal));
    }

    private const string AddedComment = "added comment";

    private ValueDict<PgCommentTarget, string> MapWithComment(PgDbSnapshot original, uint classId, uint objectId, int subId)
    {
        PgDbRows rows = original.ToRows();
        PgDbSnapshot snapshot = new(rows with
        {
            ObjectComments =
            [
                .. rows.ObjectComments,
                new ObjectCommentEntity
                {
                    ObjectId = objectId,
                    ObjectClassId = classId,
                    ObjectSubId = subId,
                    Comment = AddedComment
                }
            ]
        });
        return new PgCommentMapper(_config, snapshot, PgContextFixture.CreateLibraryScope(snapshot)).Map();
    }
}
