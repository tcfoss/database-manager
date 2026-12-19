using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public class ConstructionHelperTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private readonly PgContextFixture _fixture = fixture;
    private readonly PgConfig _config = PgTestConfig.GetTestConfig();

    [Fact]
    public async Task ResolvesNonDefaultRelationTablespaceByName()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        GetBookEditionRelation(snapshot).TablespaceId = 1663;

        PgTable table = new PgTableMapper(_config, snapshot, scope).Map().Tables[BookEditionHandle()];

        Assert.Equal("pg_default", table.Tablespace?.Name);
    }

    [Fact]
    public void RejectsRoutineBodyWithMultipleTopLevelStatements()
    {
        var helper = new ConstructionHelper(_config, new Dictionary<uint, SchemaEntity>());

        var exception = Assert.Throws<InvalidOperationException>(
            () => helper.ParseRoutineBody("SELECT 1; SELECT 2;"));

        Assert.Contains("contains 2 top-level statements", exception.Message);
    }

    private RelationEntity GetBookEditionRelation(PgDbSnapshot snapshot)
    {
        return snapshot.RelationsById[_fixture.ObjectId(PgSystemTableIds.Relation, "library_catalog", "book_edition")];
    }

    private ObjectHandle BookEditionHandle()
    {
        return ObjectHandle.Create(
            ObjectIdentifier.FromStrings(_config.CatalogName, "library_catalog", "book_edition", _config.QuoteStyle),
            _config.NameHandling);
    }
}
