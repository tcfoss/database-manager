using System.Text;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public class PgTriggerMappingTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private readonly PgContextFixture _fixture = fixture;
    private readonly PgConfig _config = PgTestConfig.GetTestConfig();

    [Fact]
    public async Task MapsTriggersGroupedByRelationAndSkipsPartitionClones()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        PgTableMappingResult tables = new PgTableMapper(_config, snapshot, scope).Map();
        PgViewMappingResult views = new PgViewMapper(_config, snapshot, scope).Map();
        uint parentTriggerId = snapshot.TriggersByRelationId.Values.SelectMany(items => items)
            .Single(trigger => trigger.Name == "tr_book_after_insert").TriggerId;
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Triggers =
            [
                .. rows.Triggers,
                new TriggerEntity
                {
                    TriggerId = 900_001,
                    RelationId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_catalog", "book"),
                    ParentTriggerId = parentTriggerId,
                    Name = "tr_book_after_insert",
                    FunctionId = _fixture.ObjectId(PgSystemTableIds.Routine, "library_catalog", "sync_book_search"),
                    UpdateColumnNumbers = [],
                    ArgumentBytes = []
                }
            ]
        });
        scope = PgContextFixture.CreateLibraryScope(snapshot);

        PgTriggerMappingResult result = new PgTriggerMapper(_config, snapshot, scope,
            tables.Tables, views.Views).Map();

        ObjectHandle bookHandle = ObjectHandle.Create(
            ObjectIdentifier.FromStrings(_config.CatalogName, "library_catalog", "book", _config.QuoteStyle),
            _config.NameHandling);
        DatabaseComponentDict<PgTrigger> bookTriggers = result.Triggers[bookHandle];
        Assert.Equal(3, bookTriggers.Count);
        PgTrigger insert = bookTriggers.Values.Single(trigger => trigger.Name.Name == "tr_book_after_insert");
        Assert.Equal("sync_book_search", insert.FunctionName.Name);
        Assert.Equal(TriggerTime.After, insert.TriggerTime);
        Assert.Equal(TriggerForEachType.Row, insert.ForEachType);
        Assert.Empty(insert.Arguments);
        ObjectHandle genreHandle = ObjectHandle.Create(
            ObjectIdentifier.FromStrings(_config.CatalogName, "library_catalog", "genre", _config.QuoteStyle),
            _config.NameHandling);
        TriggerEvent.Update update = Assert.IsType<TriggerEvent.Update>(
            result.Triggers[genreHandle].Values.Single(trigger => trigger.Name.Name == "tr_genre_set_full_name").Events[1]);
        Assert.Equal(["parent_id", "short_name"], update.Columns?.Select(column => column.Name));
    }

    [Fact]
    public async Task MapsTriggerFunctionOutsideManagedSchemas()
    {
        using var fixture = new PgContextFixture();
        TriggerEntity original = fixture.Context.Triggers.Single(trigger => trigger.Name == "tr_book_after_insert");
        const uint externalSchemaId = 900_002;
        const uint externalRoutineId = 900_003;
        fixture.Context.Schemas.Add(new SchemaEntity { SchemaId = externalSchemaId, Name = "extension_schema" });
        fixture.Context.Routines.Add(new RoutineEntity
        {
            RoutineId = externalRoutineId,
            Name = "extension_trigger",
            SchemaId = externalSchemaId,
            InputParameterTypeIds = [],
            BodySource = ""
        });
        fixture.Context.Triggers.Add(new TriggerEntity
        {
            TriggerId = 900_004,
            RelationId = original.RelationId,
            ParentTriggerId = 0,
            Name = "tr_book_extension",
            FunctionId = externalRoutineId,
            TriggerTypeFlags = original.TriggerTypeFlags,
            ArgumentCount = 2,
            UpdateColumnNumbers = [],
            ArgumentBytes = Encoding.UTF8.GetBytes("first\0second\0")
        });
        await fixture.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        (PgDbSnapshot snapshot, PgObjectScope scope) = await fixture.GetLibrarySnapshotAndScopeAsync();
        PgTableMappingResult tables = new PgTableMapper(_config, snapshot, scope).Map();
        PgViewMappingResult views = new PgViewMapper(_config, snapshot, scope).Map();

        PgTriggerMappingResult result = new PgTriggerMapper(
            _config, snapshot, scope, tables.Tables, views.Views).Map();

        ObjectHandle bookHandle = ObjectHandle.Create(
            ObjectIdentifier.FromStrings(_config.CatalogName, "library_catalog", "book", _config.QuoteStyle),
            _config.NameHandling);
        PgTrigger trigger = result.Triggers[bookHandle].Values.Single(item => item.Name.Name == "tr_book_extension");
        Assert.Equal("extension_schema", trigger.FunctionName.Schema.Name);
        Assert.Equal("extension_trigger", trigger.FunctionName.Name);
        Assert.Equal(["first", "second"], trigger.Arguments);
    }

    [Fact]
    public async Task ParsesWhenExpressionOnlyWhenCatalogHasOne()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        PgTableMappingResult tables = new PgTableMapper(_config, snapshot, scope).Map();
        PgViewMappingResult views = new PgViewMapper(_config, snapshot, scope).Map();
        PgDbRows rows = snapshot.ToRows();
        TriggerEntity trigger = rows.Triggers.Single(item => item.Name == "tr_book_after_insert");
        trigger.HasWhenClause = true;
        snapshot = new PgDbSnapshot(rows with
        {
            Deparsed = rows.Deparsed with
            {
                Objects =
                [
                    .. rows.Deparsed.Objects.Where(item =>
                        item.ClassId != PgSystemTableIds.Trigger || item.ObjectId != trigger.TriggerId),
                    new DeparsedObjectEntity
                    {
                        ClassId = PgSystemTableIds.Trigger,
                        ObjectId = trigger.TriggerId,
                        Definition = "CREATE TRIGGER tr_book_after_insert AFTER INSERT ON library_catalog.book FOR EACH ROW WHEN (NEW.title IS NOT NULL) EXECUTE FUNCTION library_catalog.sync_book_search()"
                    }
                ]
            }
        });

        PgTriggerMappingResult result = new PgTriggerMapper(
            _config, snapshot, scope, tables.Tables, views.Views).Map();

        ObjectHandle bookHandle = ObjectHandle.Create(
            ObjectIdentifier.FromStrings(_config.CatalogName, "library_catalog", "book", _config.QuoteStyle),
            _config.NameHandling);
        PgTrigger mapped = result.Triggers[bookHandle].Values.Single(item => item.Name.Name == trigger.Name);
        Assert.NotNull(mapped.When);
        Assert.NotNull(mapped.NormalizedWhen);
    }
}
