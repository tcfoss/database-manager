using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.IO;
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
}
