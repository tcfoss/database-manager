
using System.IO.Abstractions;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.App;

public partial class PgSqlFormatter(
    PgConfig config,
    IWriteFiles fileWriter,
    IParseText textParser,
    IFunctionNameProvider functionNameProvider,
    ILoadFsDefinition<PgDefinition> fsDefinitionLoader,
    ILogger<PgSqlFormatter> logger,
    IFileSystem? fileSystem = null)
    : SqlFormatter<PgConfig>(config, fileWriter, textParser, functionNameProvider, logger, fileSystem)
{
    private readonly ILoadFsDefinition<PgDefinition> _fsDefinitionLoader = fsDefinitionLoader;
    private readonly ILogger<PgSqlFormatter> _logger = logger;

    protected override PseudoTableSet? GetPseudoTableSet(bool relaxed, string? definitionFile = null)
    {
        try
        {
            PgDefinition definition = definitionFile != null
                ? Serialization.FromJson<ParsedDefinition<PgDefinition>>(FileSystem.File.ReadAllText(definitionFile)).Definition
                : _fsDefinitionLoader.LoadDefinition(relaxed: relaxed);
            return definition.ToPseudoTableSet(Config.Schemas.Keys.First());
        }
        catch (Exception ex) when (ex is not DefensiveGuardException)
        {
            s_failedToLoadDefinition(_logger, ex.Message, ex);
            return null;
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Failed to load definition file: {Message}")]
    private static partial void s_failedToLoadDefinition(ILogger logger, string message, Exception? ex);
}
