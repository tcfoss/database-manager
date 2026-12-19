using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Tests.ParserTests;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public abstract class PgDefinitionBuildingTestsBase : ParserTestsBase<PgLexer, PgParser>
{
    protected static SchemaIdentifier GetSchema()
    {
        return new SchemaIdentifier("public", new CatalogIdentifier("catalog"));
    }

    protected static PgDefinitionBuilder CreateBuilder(SourceManager? sourceManager = null, PgConfig? config = null)
    {
        return new PgDefinitionBuilder(config ?? PgTestConfig.GetTestConfig(), sourceManager ?? new SourceManager(),
            NullLogger<PgDefinitionBuilder>.Instance);
    }

    protected static PgDefinition BuildDefinition(IEnumerable<Statement> statements, int sourceId = 0)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(statements, GetSchema(), sourceId);
        return builder.ToDefinition();
    }

    protected static PgDefinition BuildDefinition(string sql, int sourceId = 0)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql, sourceId: sourceId), GetSchema(), sourceId);
        return builder.ToDefinition();
    }

    protected sealed class NameInspectingBuilder(PgConfig config)
        : PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance)
    {
        public ObjectNameAndHandle GetName(CreateTable table, SchemaIdentifier schema)
        {
            return GetAndValidateName(table, schema, null);
        }
    }
}
