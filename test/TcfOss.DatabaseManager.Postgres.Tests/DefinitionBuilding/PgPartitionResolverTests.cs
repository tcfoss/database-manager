using TcfOss.DatabaseManager.Core.Errors;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgPartitionResolverTests : PgDefinitionBuildingTestsBase
{
    [Fact]
    public void PartitionOf_RejectsParentNamesWithMoreThanThreeParts()
    {
        var builder = CreateBuilder();

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() =>
        {
            builder.ProcessStatements(ParseStatements("""
                CREATE TABLE root (id INT) PARTITION BY LIST (id);
                CREATE TABLE leaf PARTITION OF server.catalog.public.root FOR VALUES IN (1);
                """), GetSchema(), 440);
            builder.ToDefinition();
        });

        Assert.Contains("partition parent", error.Clause);
        Assert.Equal(440, error.ObjectSourceRef?.SourceId);
    }
}
