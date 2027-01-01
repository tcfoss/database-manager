using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseComms;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.MySql.Configuration;
using TcfOss.DatabaseManager.MySql.DatabaseObjects;

namespace TcfOss.DatabaseManager.MySql.App;

public partial class MyDownloadSchema(
    MyConfig config,
    ILogger<MyDownloadSchema> logger,
    ILoadDbDefinition<MyDefinition> dbLoader,
    IWriteFiles fileWriter,
    IParseText textParser,
    IFunctionNameProvider functionNameProvider) : IDownloadSchema
{
    private readonly MyConfig _config = config;
    private readonly ILogger<MyDownloadSchema> _logger = logger;
    private readonly ILoadDbDefinition<MyDefinition> _dbLoader = dbLoader;
    private readonly IWriteFiles _fileWriter = fileWriter;
    private readonly IParseText _textParser = textParser;
    private readonly IFunctionNameProvider _functionNameProvider = functionNameProvider;

    public async Task ExecuteAsync()
    {
        s_logBeginningDownload(_logger, _config.ProjectDirectory);

        MyDefinition definition = await _dbLoader.LoadDefinitionAsync();

        var formatContext = new DifferFormatManager()
        {
            QuoteStyle = _config.QuoteStyle,
            AttributeDefaults = _config.AttributeDefaults,
            Formatting = _config.DifferFormatting,
        };
        using var formatter = new Formatter(_config, _textParser, _functionNameProvider);

        foreach ((SchemaIdentifier schemaId, MySchemaMapping schema) in _config.Schemas)
        {
            s_logSavingSchema(_logger, schemaId, schema.RootPath);

            WriteTables(schema.RootPath, definition, schemaId, formatContext, formatter);

            WriteTriggers(schema.RootPath, definition, schemaId, formatContext, formatter);

            WriteFunctions(schema.RootPath, definition, schemaId, formatContext, formatter);

            WriteProcedures(schema.RootPath, definition, schemaId, formatContext, formatter);

            WriteViews(schema.RootPath, definition, schemaId, formatContext, formatter);

            WriteEvents(schema.RootPath, definition, schemaId, formatContext, formatter);
        }
    }

    private void WriteTables(string rootDir, MyDefinition definition, SchemaIdentifier schemaId, DifferFormatManager formatContext, Formatter formatter)
    {
        foreach ((ObjectHandle objectKey, MyTable table) in definition.Tables.Where(x => x.Key.Schema == schemaId.Name).OrderBy(x => x.Key.Name))
        {
            string dirPath = Path.Combine(rootDir, "Tables");
            _fileWriter.CreateDirectory(dirPath);

            string fpath = Path.Combine(dirPath, objectKey.Name + ".sql");

            DifferFormatManager subFormatContext = formatContext with { Table = table };

            s_logWritingObject(_logger, "table", objectKey, fpath);
            CreateTable stmt = table.ToCreateStatement(_config.Formatting.ObjectNamePrefixWithSchema, subFormatContext);

            WriteStatement(fpath, stmt, formatter);
        }
    }

    private void WriteTriggers(string rootDir, MyDefinition definition, SchemaIdentifier schemaId, DifferFormatManager formatContext, Formatter formatter)
    {
        string dirPath = Path.Combine(rootDir, "Triggers");
        _fileWriter.CreateDirectory(dirPath);
        foreach ((ObjectHandle objectKey, MyTrigger trigger) in definition.Triggers.Where(x => x.Key.Schema == schemaId.Name).OrderBy(x => x.Key.Name))
        {
            string fpath = Path.Combine(dirPath, objectKey.Name + ".sql");

            s_logWritingObject(_logger, "trigger", objectKey, fpath);

            CreateTrigger stmt = trigger.ToCreateStatement(_config.Formatting.ObjectNamePrefixWithSchema, formatContext);
            WriteStatement(fpath, stmt, formatter, useDelimiter: true);
        }
    }

    private void WriteFunctions(string rootDir, MyDefinition definition, SchemaIdentifier schemaId, DifferFormatManager formatContext, Formatter formatter)
    {
        string dirPath = Path.Combine(rootDir, "Functions");
        _fileWriter.CreateDirectory(dirPath);
        foreach ((ObjectHandle objectKey, MyStoredFunction function) in definition.Functions.Where(x => x.Key.Schema == schemaId.Name).OrderBy(x => x.Key.Name))
        {
            string fpath = Path.Combine(dirPath, objectKey.Name + ".sql");

            s_logWritingObject(_logger, "function", objectKey, fpath);

            CreateFunction stmt = function.ToCreateStatement(_config.Formatting.ObjectNamePrefixWithSchema, formatContext);
            WriteStatement(fpath, stmt, formatter, useDelimiter: true);
        }
    }

    private void WriteProcedures(string rootDir, MyDefinition definition, SchemaIdentifier schemaId, DifferFormatManager formatContext, Formatter formatter)
    {
        string dirPath = Path.Combine(rootDir, "Procedures");
        _fileWriter.CreateDirectory(dirPath);
        foreach ((ObjectHandle objectKey, MyStoredProcedure procedure) in definition.Procedures.Where(x => x.Key.Schema == schemaId.Name).OrderBy(x => x.Key.Name))
        {
            string fpath = Path.Combine(dirPath, objectKey.Name + ".sql");

            s_logWritingObject(_logger, "procedure", objectKey, fpath);

            CreateProcedure stmt = procedure.ToCreateStatement(_config.Formatting.ObjectNamePrefixWithSchema, formatContext);
            WriteStatement(fpath, stmt, formatter, useDelimiter: true);
        }
    }

    private void WriteViews(string rootDir, MyDefinition definition, SchemaIdentifier schemaId, DifferFormatManager formatContext, Formatter formatter)
    {
        string dirPath = Path.Combine(rootDir, "Views");
        _fileWriter.CreateDirectory(dirPath);
        foreach ((ObjectHandle objectKey, MyView view) in definition.Views.Where(x => x.Key.Schema == schemaId.Name).OrderBy(x => x.Key.Name))
        {
            string fpath = Path.Combine(dirPath, objectKey.Name + ".sql");

            s_logWritingObject(_logger, "view", objectKey, fpath);

            CreateView stmt = view.ToCreateStatement(_config.Formatting.ObjectNamePrefixWithSchema, formatContext);
            WriteStatement(fpath, stmt, formatter);
        }
    }

    private void WriteEvents(string rootDir, MyDefinition definition, SchemaIdentifier schemaId, DifferFormatManager formatContext, Formatter formatter)
    {
        string dirPath = Path.Combine(rootDir, "Events");
        _fileWriter.CreateDirectory(dirPath);
        foreach ((ObjectHandle objectKey, MyEvent evt) in definition.Events.Where(x => x.Key.Schema == schemaId.Name).OrderBy(x => x.Key.Name))
        {
            string fpath = Path.Combine(dirPath, objectKey.Name + ".sql");

            s_logWritingObject(_logger, "event", objectKey, fpath);

            CreateEvent stmt = evt.ToCreateStatement(_config.Formatting.ObjectNamePrefixWithSchema, formatContext);
            WriteStatement(fpath, stmt, formatter, useDelimiter: true);
        }
    }

    private void WriteStatement(string path, Statement statement, Formatter formatter, bool useDelimiter = false)
    {
        string sql = formatter.GetFormatted(statement);
        if (useDelimiter)
        {
            sql = $"DELIMITER //{Environment.NewLine}{Environment.NewLine}{sql[..^1]}//{Environment.NewLine}{Environment.NewLine}DELIMITER ;";
        }
        _fileWriter.WriteTextToFile(path, sql + Environment.NewLine, FileExistsAction.Overwrite);
    }

    #region Log Delegates
    [LoggerMessage(EventId = 0, Level = LogLevel.Debug, Message = "Writing {ObjectType} '{ObjectKey}' to '{FilePath}'.")]
    private static partial void s_logWritingObject(ILogger logger, string objectType, ObjectHandle objectKey, string filePath);

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Beginning definition download to '{RootDirectory}'.")]
    private static partial void s_logBeginningDownload(ILogger logger, string rootDirectory);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Saving schema '{SchemaName}' definition to '{SchemaDir}'.")]
    private static partial void s_logSavingSchema(ILogger logger, string schemaName, string schemaDir);

    #endregion Log Delegates
}
