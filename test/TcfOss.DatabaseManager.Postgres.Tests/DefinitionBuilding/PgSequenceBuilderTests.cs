using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgSequenceBuilderTests : PgDefinitionBuildingTestsBase
{
    [Fact]
    public void CreateSequence_RejectsIdentityOnlySequenceNameOption()
    {
        var statement = Assert.IsType<CreateSequence>(ParseStatement("CREATE SEQUENCE ids"));
        statement = statement with
        {
            Options = [new PgStatementSequenceOption.SequenceName(new ObjectName([new Identifier("other")]))]
        };
        var builder = CreateBuilder();

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() =>
        {
            builder.ProcessStatements([statement], GetSchema(), 410);
            builder.ToDefinition();
        });
        Assert.Contains("SEQUENCE NAME", error.Clause);
        Assert.Equal(410, error.ObjectSourceRef?.SourceId);
    }
}
