using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseComms;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.App;

public partial class PgDownloadSchema(
    PgConfig config,
    ILogger<PgDownloadSchema> logger,
    ILoadDbDefinition<PgDefinition> dbLoader,
    IWriteFiles fileWriter,
    IParseText textParser,
    IFunctionNameProvider functionNameProvider) : IDownloadSchema
{
    private readonly PgConfig _config = config;
    private readonly ILogger<PgDownloadSchema> _logger = logger;
    private readonly ILoadDbDefinition<PgDefinition> _dbLoader = dbLoader;
    private readonly IWriteFiles _fileWriter = fileWriter;
    private readonly IParseText _textParser = textParser;
    private readonly IFunctionNameProvider _functionNameProvider = functionNameProvider;

    public async Task ExecuteAsync()
    {
        s_logBeginningDownload(_logger, _config.ProjectDirectory);

        PgDefinition definition = await _dbLoader.LoadDefinitionAsync();

        var formatContext = new DifferFormatManager()
        {
            QuoteStyle = _config.QuoteStyle,
            AttributeDefaults = _config.AttributeDefaults,
            Formatting = _config.DifferFormatting,
        };
        using var formatter = new Formatter(_config, _textParser, _functionNameProvider);

        foreach ((SchemaIdentifier schemaId, PgSchemaMapping schema) in _config.Schemas)
        {
            s_logSavingSchema(_logger, schemaId, schema.RootPath);

            WriteTables(schema.RootPath, definition, schemaId, formatContext, formatter);
        }
    }

    private void WriteTables(string rootDir, PgDefinition definition, SchemaIdentifier schemaId, DifferFormatManager formatContext, Formatter formatter)
    {
        PgTable[] tables = [.. definition.Tables
            .Where(entry => entry.Key.Schema == schemaId.Name)
            .OrderBy(entry => entry.Key.Name, StringComparer.Ordinal)
            .Select(entry => entry.Value)];
        if (tables.Length == 0)
        {
            return;
        }

        string dirPath = Path.Combine(rootDir, "Tables");
        _fileWriter.CreateDirectory(dirPath);
        foreach (PgTable table in tables)
        {
            string fpath = Path.Combine(dirPath, table.Name.Name + ".sql");
            s_logWritingObject(_logger, "table", table.Name, fpath);

            CreateTable stmt = table.ToCreateStatement(_config.Formatting.ObjectNamePrefixWithSchema, formatContext with { Table = table });
            _fileWriter.WriteTextToFile(fpath, formatter.GetFormatted(stmt) + Environment.NewLine, FileExistsAction.Overwrite);
        }
    }

    #region Log Delegates
    [LoggerMessage(EventId = 0, Level = LogLevel.Debug, Message = "Writing {ObjectType} '{ObjectKey}' to '{FilePath}'.")]
    private static partial void s_logWritingObject(ILogger logger, string objectType, ObjectIdentifier objectKey, string filePath);

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Beginning definition download to '{RootDirectory}'.")]
    private static partial void s_logBeginningDownload(ILogger logger, string rootDirectory);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Saving schema '{SchemaName}' definition to '{SchemaDir}'.")]
    private static partial void s_logSavingSchema(ILogger logger, string schemaName, string schemaDir);

    #endregion Log Delegates
}
