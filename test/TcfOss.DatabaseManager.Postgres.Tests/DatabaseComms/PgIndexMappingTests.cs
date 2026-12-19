using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public class PgIndexMappingTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private readonly PgContextFixture _fixture = fixture;
    private readonly PgConfig _config = PgTestConfig.GetTestConfig();

    [Fact]
    public async Task PrimaryKeyAndUniqueBackingIndexStorageOptionsAttachToTheirConstraints()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        SetIndexDefinition(snapshot, "library_catalog", "book_edition_pkey",
            "CREATE UNIQUE INDEX book_edition_pkey ON library_catalog.book_edition USING btree (book_id, format) WITH (fillfactor='70')");
        SetIndexDefinition(snapshot, "library_catalog", "uc_contributor",
            "CREATE UNIQUE INDEX uc_contributor ON library_catalog.contributor USING btree (first_name, last_name, disambiguation) WITH (deduplicate_items=off) TABLESPACE fast");

        PgTableMappingResult result = new PgTableMapper(_config, snapshot, scope).Map();

        PgTable edition = result.Tables[Handle("library_catalog", "book_edition")];
        Assert.Equal(70u, edition.PrimaryKey?.BackingIndex.FillFactor);
        Assert.Null(edition.PrimaryKey?.BackingIndex.Tablespace);
        Assert.DoesNotContain(edition.Indexes.Values, index => index.Name.Name == "book_edition_pkey");

        PgTable contributor = result.Tables[Handle("library_catalog", "contributor")];
        PgTableConstraint.Unique unique = Assert.Single(contributor.UniqueConstraints.Values);
        Assert.False(unique.BackingIndex.DeduplicateItems);
        Assert.Equal("fast", unique.BackingIndex.Tablespace?.Name);
        Assert.DoesNotContain(contributor.Indexes.Values, index => index.Name.Name == "uc_contributor");
    }

    [Fact]
    public async Task ExclusionBackingIndexStorageOptionsAttachToTheExclusionConstraint()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        ConstraintEntity constraint = GetConstraint(snapshot, "uc_contributor");
        constraint.ConstraintKind = 'x';
        snapshot.DeparsedObjectsByObject[(PgSystemTableIds.Constraint, constraint.ConstraintId)].Definition =
            "EXCLUDE USING btree (first_name WITH =, last_name WITH =, disambiguation WITH =)";
        SetIndexDefinition(snapshot, "library_catalog", "uc_contributor",
            "CREATE INDEX uc_contributor ON library_catalog.contributor USING btree (first_name, last_name, disambiguation) WITH (fillfactor='60')");

        PgTable contributor = new PgTableMapper(_config, snapshot, scope).Map()
            .Tables[Handle("library_catalog", "contributor")];

        PgTableConstraint.Exclusion exclusion = Assert.Single(contributor.Exclusions.Values);
        Assert.Equal(60u, exclusion.BackingIndex.FillFactor);
        Assert.DoesNotContain(contributor.Indexes.Values, index => index.Name.Name == "uc_contributor");
    }

    [Theory]
    [InlineData('u')]
    [InlineData('x')]
    public async Task InheritedConstraintBackingIndexIsNotMappedAsStandaloneIndex(char kind)
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        ConstraintEntity constraint = GetConstraint(snapshot, "uc_contributor");
        constraint.ConstraintKind = kind;
        constraint.IsLocal = false;
        constraint.InheritedCount = 1;

        PgTable contributor = new PgTableMapper(_config, snapshot, scope).Map()
            .Tables[Handle("library_catalog", "contributor")];

        Assert.Empty(contributor.UniqueConstraints.Values);
        Assert.Empty(contributor.Exclusions.Values);
        Assert.DoesNotContain(contributor.Indexes.Values, index => index.Name.Name == "uc_contributor");
    }

    [Fact]
    public async Task ExcludedIndexNameIsNotMapped()
    {
        (PgDbSnapshot snapshot, PgObjectScope _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        var scope = new PgObjectScope(snapshot, new Dictionary<string, IReadOnlyCollection<string>>
        {
            ["library_catalog"] = ["idx_active_edition_accession"],
            ["library_identity"] = [],
            ["library_activity"] = []
        });

        PgTable edition = new PgTableMapper(_config, snapshot, scope).Map()
            .Tables[Handle("library_catalog", "book_edition")];

        Assert.Empty(edition.Indexes.Values);
    }

    [Fact]
    public async Task TableWithoutConstraintsMapsOnlyManagedStandaloneIndexes()
    {
        (PgDbSnapshot originalSnapshot, PgObjectScope _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        uint tableId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_catalog", "book_search");
        PgDbRows rows = originalSnapshot.ToRows();
        PgDbSnapshot snapshot = new(rows with
        {
            Constraints = [.. rows.Constraints.Where(constraint => constraint.RelationId != tableId)]
        });

        PgTable search = new PgTableMapper(_config, snapshot, PgContextFixture.CreateLibraryScope(snapshot)).Map()
            .Tables[Handle("library_catalog", "book_search")];

        Assert.Null(search.PrimaryKey);
        Assert.NotEqual("book_search_pkey", Assert.Single(search.Indexes.Values).Name.Name);
    }

    [Fact]
    public async Task PartitionWithUnmanagedParentThrows()
    {
        (PgDbSnapshot snapshot, PgObjectScope _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        var scope = new PgObjectScope(snapshot, new Dictionary<string, IReadOnlyCollection<string>>
        {
            ["library_catalog"] = [],
            ["library_identity"] = [],
            ["library_activity"] = ["branch_closure"]
        });

        var exception = Assert.Throws<InvalidOperationException>(() => new PgTableMapper(_config, snapshot, scope).Map());

        Assert.Contains("branch_closure", exception.Message);
        Assert.Contains("absent", exception.Message);
    }

    [Fact]
    public async Task PartitionCycleThrowsDefensiveGuard()
    {
        (PgDbSnapshot original, _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        uint parentId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_activity", "branch_closure");
        uint childId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_activity", "branch_closure_2026");
        original.RelationsById[parentId].IsPartition = true;
        original.DeparsedRelationsByRelationId[parentId].PartitionBound = "DEFAULT";
        PgDbRows rows = original.ToRows();
        var snapshot = new PgDbSnapshot(rows with
        {
            RelationInheritances =
            [
                .. rows.RelationInheritances,
                new RelationInheritanceEntity { RelationId = parentId, ParentRelationId = childId, SequenceNumber = 1 }
            ]
        });

        var exception = Assert.Throws<InvalidOperationException>(
            () => new PgTableMapper(_config, snapshot, PgContextFixture.CreateLibraryScope(snapshot)).Map());

        Assert.Contains("Partition relationship cycle", exception.Message);
    }

    private static void SetIndexDefinition(PgDbSnapshot snapshot, string schema, string name, string definition)
    {
        RelationEntity index = snapshot.RelationsById.Values.Single(
            relation => relation.Name == name && snapshot.SchemasById[relation.SchemaId].Name == schema);
        snapshot.DeparsedRelationsByRelationId[index.RelationId].IndexDefinition = definition;
    }

    private static ConstraintEntity GetConstraint(PgDbSnapshot snapshot, string name)
    {
        return snapshot.ConstraintsByRelationId.Values.SelectMany(rows => rows).Single(row => row.Name == name);
    }

    private ObjectHandle Handle(string schema, string name)
    {
        return ObjectHandle.Create(
            ObjectIdentifier.FromStrings(_config.CatalogName, schema, name, _config.QuoteStyle),
            _config.NameHandling);
    }
}
