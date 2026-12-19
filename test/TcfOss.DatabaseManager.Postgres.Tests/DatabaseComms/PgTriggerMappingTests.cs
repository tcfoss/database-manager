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
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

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

    [Fact]
    public async Task MapsStatementLevelBeforeTriggerWithDeleteAndTruncateEvents()
    {
        TriggerMappingInput input = await GetInputAsync("tr_book_before_delete");
        input.Trigger.TriggerTypeFlags = 2 | 8 | 32;

        PgTrigger trigger = MapTrigger(input);

        Assert.Equal(TriggerTime.Before, trigger.TriggerTime);
        Assert.Equal(TriggerForEachType.Statement, trigger.ForEachType);
        Assert.Collection(trigger.Events,
            item => Assert.IsType<TriggerEvent.Delete>(item),
            item => Assert.IsType<TriggerEvent.Truncate>(item));
        Assert.Null(trigger.ConstraintOptions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MapsConstraintTriggerOptions(bool hasReferencedRelation)
    {
        TriggerMappingInput input = await GetInputAsync("tr_book_after_insert");
        input.Trigger.ConstraintId = 900_001;
        input.Trigger.ReferencedRelationId = hasReferencedRelation
            ? _fixture.ObjectId(PgSystemTableIds.Relation, "library_catalog", "genre")
            : 0;
        input.Trigger.IsDeferrable = true;
        input.Trigger.IsInitiallyDeferred = true;

        PgTrigger trigger = MapTrigger(input);

        PgTriggerConstraintOptions options = Assert.IsType<PgTriggerConstraintOptions>(trigger.ConstraintOptions);
        Assert.Equal(hasReferencedRelation ? "genre" : null, options.FromTable?.Name);
        Assert.True(options.Deferrable);
        Assert.True(options.InitiallyDeferred);
    }

    [Fact]
    public async Task MapsTransitionTableNames()
    {
        TriggerMappingInput input = await GetInputAsync("tr_book_after_update");
        input.Trigger.TriggerTypeFlags = 16;
        input.Trigger.OldTransitionTableName = "old_books";
        input.Trigger.NewTransitionTableName = "new_books";

        PgTrigger trigger = MapTrigger(input);

        Assert.Equal("old_books", trigger.OldTransitionTable?.Name);
        Assert.Equal("new_books", trigger.NewTransitionTable?.Name);
        Assert.Equal(TriggerForEachType.Statement, trigger.ForEachType);
    }

    [Fact]
    public async Task MapsInsteadOfTriggerOnView()
    {
        TriggerMappingInput input = await GetInputAsync("tr_book_after_insert");
        input.Trigger.RelationId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_activity", "available_books");
        input.Trigger.TriggerTypeFlags = 1 | 4 | 64;

        PgTriggerMappingResult result = Map(input);

        ObjectHandle viewHandle = ObjectHandle.Create(
            ObjectIdentifier.FromStrings(_config.CatalogName, "library_activity", "available_books", _config.QuoteStyle),
            _config.NameHandling);
        PgTrigger trigger = Assert.Single(result.Triggers[viewHandle].Values);
        Assert.Equal(TriggerTime.InsteadOf, trigger.TriggerTime);
        Assert.Equal("available_books", trigger.OnTable.Name);
    }

    [Theory]
    [InlineData("book")]
    [InlineData("tr_book_before_delete")]
    public async Task SkipsTriggersOnExcludedRelationsOrWithExcludedNames(string excludedName)
    {
        TriggerMappingInput input = await GetInputAsync("tr_book_before_delete");
        var scope = new PgObjectScope(new PgDbSnapshot(input.Rows), new Dictionary<string, IReadOnlyCollection<string>>
        {
            ["library_catalog"] = [excludedName],
            ["library_identity"] = [],
            ["library_activity"] = []
        });

        PgTriggerMappingResult result = new PgTriggerMapper(_config, new PgDbSnapshot(input.Rows), scope,
            input.Tables, input.Views).Map();

        Assert.DoesNotContain(result.Triggers.Values.SelectMany(triggers => triggers.Values),
            trigger => trigger.Name.Name == "tr_book_before_delete");
    }

    [Theory]
    [MemberData(nameof(InvalidTriggerRows), DisableDiscoveryEnumeration = true)]
    public async Task RejectsInconsistentTriggerCatalogRows(Action<TriggerEntity> mutate, string expectedMessage)
    {
        TriggerMappingInput input = await GetInputAsync("tr_book_before_delete");
        mutate(input.Trigger);

        var exception = Assert.Throws<InvalidOperationException>(() => Map(input));

        Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
    }

    public static TheoryData<Action<TriggerEntity>, string> InvalidTriggerRows => new()
    {
        { trigger => trigger.TriggerTypeFlags = 2 | 64 | 4, "has conflicting timing flags" },
        { trigger => trigger.TriggerTypeFlags = 1, "has no event flags" },
        { trigger => trigger.ArgumentCount = -1, "has a negative argument count" },
        {
            trigger =>
            {
                trigger.ArgumentCount = 1;
                trigger.ArgumentBytes = Encoding.UTF8.GetBytes("unterminated");
            },
            "has malformed argument bytes"
        },
        {
            trigger =>
            {
                trigger.ArgumentCount = 1;
                trigger.ArgumentBytes = Encoding.UTF8.GetBytes("first\0second\0");
            },
            "argument count inconsistent with its argument bytes"
        },
        { trigger => trigger.HasWhenClause = true, "has no WHEN expression" },
    };

    [Fact]
    public async Task RejectsTriggerOnRelationThatWasNotMapped()
    {
        TriggerMappingInput input = await GetInputAsync("tr_book_before_delete");

        var exception = Assert.Throws<InvalidOperationException>(() => Map(input with
        {
            Tables = [with(_config.NameHandling)]
        }));

        Assert.Contains("refers to an unmapped relation", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsWhenClauseWhoseDeparsedDefinitionIsNotCreateTrigger()
    {
        TriggerMappingInput input = await GetInputAsync("tr_book_before_delete");
        input.Trigger.HasWhenClause = true;
        PgDbRows rows = input.Rows with
        {
            Deparsed = input.Rows.Deparsed with
            {
                Objects =
                [
                    .. input.Rows.Deparsed.Objects.Select(item =>
                        item.ClassId == PgSystemTableIds.Trigger && item.ObjectId == input.Trigger.TriggerId
                            ? item with { Definition = "SELECT 1" }
                            : item)
                ]
            }
        };

        var exception = Assert.Throws<InvalidOperationException>(() => Map(input with { Rows = rows }));

        Assert.Contains("has no WHEN expression", exception.Message, StringComparison.Ordinal);
    }

    private async Task<TriggerMappingInput> GetInputAsync(string triggerName)
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        PgTableMappingResult tables = new PgTableMapper(_config, snapshot, scope).Map();
        PgViewMappingResult views = new PgViewMapper(_config, snapshot, scope).Map();
        PgDbRows rows = snapshot.ToRows();
        return new TriggerMappingInput(rows, rows.Triggers.Single(trigger => trigger.Name == triggerName),
            tables.Tables, views.Views);
    }

    private PgTriggerMappingResult Map(TriggerMappingInput input)
    {
        var snapshot = new PgDbSnapshot(input.Rows);
        return new PgTriggerMapper(_config, snapshot, PgContextFixture.CreateLibraryScope(snapshot),
            input.Tables, input.Views).Map();
    }

    private PgTrigger MapTrigger(TriggerMappingInput input)
    {
        return Map(input).Triggers.Values.SelectMany(triggers => triggers.Values)
            .Single(trigger => trigger.Name.Name == input.Trigger.Name);
    }

    private sealed record TriggerMappingInput(
        PgDbRows Rows,
        TriggerEntity Trigger,
        DatabaseObjectDict<PgTable> Tables,
        DatabaseObjectDict<PgView> Views);
}
