using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public class PgViewMappingTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private readonly PgContextFixture _fixture = fixture;
    private readonly PgConfig _config = PgTestConfig.GetTestConfig();

    [Fact]
    public async Task MapsViewAndMaterializedViewDefinitions()
    {
        PgViewMappingResult result = await MapAsync();

        PgView view = result.Views[Handle("library_activity", "available_books")];
        Assert.Equal(["book_id", "full_title"], view.OutputColumns.Select(column => column.Name));
        Assert.IsType<SelectBody.SimpleSelectQuery>(view.Body.Body);

        PgMaterializedView materializedView = result.MaterializedViews[Handle("library_activity", "book_rental_totals")];
        Assert.Equal(["book_id", "rental_count"], materializedView.OutputColumns.Select(column => column.Name));
        Assert.Equal("heap", materializedView.AccessMethod.Name);
        Assert.False(materializedView.WithData);
        Assert.Equal(
            "idx_book_rental_totals_book_id",
            Assert.Single(materializedView.Indexes.Values).Name.Name);
    }

    [Fact]
    public async Task MapsViewOptionsAndMaterializedViewStorageParameters()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        RelationEntity viewRow = snapshot.RelationsById[
            _fixture.ObjectId(PgSystemTableIds.Relation, "library_activity", "available_books")];
        viewRow.StorageOptions = ["security_barrier=true", "security_invoker=true", "check_option=local"];
        RelationEntity materializedViewRow = snapshot.RelationsById[
            _fixture.ObjectId(PgSystemTableIds.Relation, "library_activity", "book_rental_totals")];
        materializedViewRow.StorageOptions = ["fillfactor=70", "autovacuum_enabled=true"];
        materializedViewRow.IsPopulated = true;
        snapshot.DeparsedRelationsByRelationId[materializedViewRow.RelationId].ToastStorageOptions =
            ["autovacuum_enabled=false"];

        PgViewMappingResult result = new PgViewMapper(_config, snapshot, scope).Map();

        PgView view = result.Views[Handle("library_activity", "available_books")];
        Assert.True(view.SecurityBarrier);
        Assert.True(view.SecurityInvoker);
        Assert.Equal(ViewCheckOptionScope.Local, view.CheckOption);

        PgMaterializedView materializedView = result.MaterializedViews[Handle("library_activity", "book_rental_totals")];
        Assert.True(materializedView.WithData);
        Assert.Collection(
            materializedView.StorageParameters,
            parameter => Assert.True(Assert.IsType<Value.Boolean>(parameter.Value).Value),
            parameter => Assert.Equal("70", Assert.IsType<Value.Number>(parameter.Value).Value),
            parameter =>
            {
                Assert.Equal(["toast", "autovacuum_enabled"], parameter.Name.Values.Select(part => part.Name));
                Assert.False(Assert.IsType<Value.Boolean>(parameter.Value).Value);
            });
    }

    [Fact]
    public async Task ZeroTablespaceOidUsesDatabaseDefaultInsteadOfSessionDefault()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        var config = _config with { ServerDefaults = _config.ServerDefaults with { Tablespace = new Identifier("fast") } };
        PgTable table = new PgTableMapper(config, snapshot, scope).Map().Tables[Handle("library_catalog", "book")];
        PgMaterializedView view = new PgViewMapper(config, snapshot, scope).Map()
            .MaterializedViews[Handle("library_activity", "book_rental_totals")];

        Assert.Equal(config.ServerDefaults.CatalogTablespace.Name, table.Tablespace?.Name);
        Assert.Equal(config.ServerDefaults.CatalogTablespace.Name, view.Tablespace.Name);
    }

    [Theory]
    [InlineData(new[] { "fillfactor=70" }, null, "fillfactor")]
    [InlineData(null, new[] { "autovacuum_enabled=false" }, "toast.autovacuum_enabled")]
    public async Task MapsMaterializedViewStorageParametersFromEitherOptionList(
        string[]? options, string[]? toastOptions, string expectedName)
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        uint relationId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_activity", "book_rental_totals");
        snapshot.RelationsById[relationId].StorageOptions = options;
        snapshot.DeparsedRelationsByRelationId[relationId].ToastStorageOptions = toastOptions;

        PgMaterializedView materializedView = new PgViewMapper(_config, snapshot, scope).Map()
            .MaterializedViews[Handle("library_activity", "book_rental_totals")];

        Assert.Equal(expectedName, string.Join('.', Assert.Single(materializedView.StorageParameters).Name.Values.Select(part => part.Name)));
    }

    [Fact]
    public async Task MaterializedViewWithoutIndexRowsMapsNoIndexes()
    {
        (PgDbSnapshot originalSnapshot, PgObjectScope _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        uint relationId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_activity", "book_rental_totals");
        PgDbRows rows = originalSnapshot.ToRows();
        PgDbSnapshot snapshot = new(rows with
        {
            Indexes = [.. rows.Indexes.Where(index => index.RelationId != relationId)]
        });

        PgMaterializedView materializedView = new PgViewMapper(_config, snapshot, PgContextFixture.CreateLibraryScope(snapshot)).Map()
            .MaterializedViews[Handle("library_activity", "book_rental_totals")];

        Assert.Empty(materializedView.Indexes.Values);
    }

    private async Task<PgViewMappingResult> MapAsync()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        return new PgViewMapper(_config, snapshot, scope).Map();
    }

    private ObjectHandle Handle(string schema, string name)
    {
        return ObjectHandle.Create(
            ObjectIdentifier.FromStrings(_config.CatalogName, schema, name, _config.QuoteStyle),
            _config.NameHandling);
    }
}
