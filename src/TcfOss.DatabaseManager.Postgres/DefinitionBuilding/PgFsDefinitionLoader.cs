using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgFsDefinitionLoader(
    PgConfig config,
    IReadSchemaMapFiles fileLoader,
    IParseText textParser,
    SourceManager sourceManager,
    IFunctionNameProvider functionNameProvider,
    ILoggerFactory loggerFactory
) : FsDefinitionLoaderBase<PgDefinitionBuilder, PgDefinition, PgConfig, PgSchemaMapping>(
    config,
    fileLoader,
    textParser,
    sourceManager,
    functionNameProvider,
    loggerFactory
)
{
    protected override PgDefinitionBuilder GetBuilder(bool relaxed)
    {
        if (relaxed)
        {
            throw new NotSupportedException("Relaxed mode is not yet supported for PgDefinitionBuilder.");
        }
        return new PgDefinitionBuilder(Config, SourceManager, LoggerFactory.CreateLogger<PgDefinitionBuilder>());
    }
}
