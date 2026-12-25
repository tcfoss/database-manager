using System.IO.Abstractions;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.DefinitionMapping;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Lexing;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements;

namespace TcfOss.DatabaseManager.Core.App;

public class CommandRunner<TConfig>(
    TConfig config,
    ILexer lexer,
    IParser parser,
    IWriteFiles fileWriter,
    IFormatSqlFiles sqlFormatter,
    IFileSystem fileSystem
) : IRunCommands
    where TConfig : ConfigBase
{
    protected TConfig Config { get; } = config;
    protected IParser Parser { get; } = parser;
    protected ILexer Lexer { get; } = lexer;
    protected IFileSystem FileSystem { get; } = fileSystem;
    protected IWriteFiles FileWriter { get; } = fileWriter;
    private IFormatSqlFiles SqlFormatter { get; } = sqlFormatter;

    public virtual void ParseFiles(string[] files, string outputPattern, bool includeMeta = false, FileExistsAction fileExistsAction = FileExistsAction.Skip)
    {
        FileParser fileParser = new(Lexer, Parser, FileSystem);
        var serializationSettings = new SerializationSettings
        {
            OmitMetaData = !includeMeta,
            OmitPreNonSql = !includeMeta,
            OmitRawText = true
        };

        foreach (string f in files)
        {
            SqlValueList<Statement> statements = fileParser.ParseFile(f, out _);

            string fileName = Path.GetFileNameWithoutExtension(f);
            string outputFile = outputPattern.Replace("{fileName}", fileName);
            FileWriter.WriteTextToFile(outputFile, Serialization.ToJson(statements, serializationSettings), fileExistsAction);
        }
    }

    public virtual void ParseDefinition(string outputPath, bool relaxed = false, bool includeMeta = false, bool includeRawText = false, bool includeSourceRef = false, FileExistsAction fileExistsAction = FileExistsAction.Error)
    {
        throw new CommandException.SpecificDialectRequired("parse-definition");
    }

    public virtual void FormatSql(string[] files, string? outputPattern, bool noBackup = false, bool relaxed = true, FileExistsAction fileExistsAction = FileExistsAction.Overwrite, string? definitionFile = null)
    {
        SqlFormatter.FormatSql(files, outputPattern, noBackup, relaxed, fileExistsAction, definitionFile);
    }

    public virtual Task DownloadSchemaAsync()
    {
        throw new CommandException.SpecificDialectRequired("download-schema");
    }

    public virtual Task ComputeChangesAsync(string? outputPath, FileExistsAction fileExistsAction = FileExistsAction.Error)
    {
        throw new CommandException.SpecificDialectRequired("compute-changes");
    }

    public void ValidateConfiguration(bool printConfig, TextWriter output)
    {
        if (printConfig)
        {
            string configJson = Serialization.ToYaml(Config);
            output.WriteLine(configJson);
        }
        else
        {
            output.WriteLine($"Database connection available: {Config.DatabaseAvailable}");
        }
    }
}

public partial class CommandRunner<TConfig, TDefinition>(
    TConfig config,
    ILexer lexer,
    IParser parser,
    IFormatSqlFiles sqlFormatter,
    ILoadFsDefinition<TDefinition> fsLoader,
    IDownloadSchema schemaDownloader,
    IWriteFiles fileWriter,
    IComputeChanges changeComputer,
    SourceManager sourceManager,
    IFileSystem fileSystem,
    ILogger<CommandRunner<TConfig, TDefinition>> logger)
    : CommandRunner<TConfig>(config, lexer, parser, fileWriter, sqlFormatter, fileSystem)
    where TConfig : ConfigBase
    where TDefinition : class
{
    private readonly ILoadFsDefinition<TDefinition> _fsLoader = fsLoader;
    private readonly IDownloadSchema _schemaDownloader = schemaDownloader;
    private readonly IComputeChanges _changeComputer = changeComputer;
    private readonly SourceManager _sourceManager = sourceManager;
    private readonly ILogger<CommandRunner<TConfig, TDefinition>> _logger = logger;

    public override void ParseDefinition(string outputPath, bool relaxed = false, bool includeMeta = false, bool includeRawText = false, bool includeSourceRef = false, FileExistsAction fileExistsAction = FileExistsAction.Error)
    {
        if (Config == null)
        {
            throw new CommandException.ConfigurationRequired("parse-definition");
        }

        s_logBeginParseDefinition(_logger, Config.Dialect, Config.ProjectDirectory);
        TDefinition definition = _fsLoader.LoadDefinition(relaxed: relaxed);
        var parsedDefinition = new ParsedDefinition<TDefinition>
        {
            Version = typeof(TDefinition).Assembly.GetName().Version!,
            ParsedDate = DateTime.UtcNow,
            Definition = definition,
            Sources = _sourceManager,
        };
        var serializationSettings = new SerializationSettings
        {
            OmitMetaData = !includeMeta,
            OmitPreNonSql = !includeMeta,
            OmitRawText = !includeRawText,
            OmitSourceRef = !includeSourceRef
        };
        string outputText = Serialization.ToJson(parsedDefinition, serializationSettings);

        string outputFullPath = Path.GetFullPath(outputPath);
        FileWriter.WriteTextToFile(outputFullPath, outputText, fileExistsAction);
        s_logCompleteParseDefinition(_logger, Config.Dialect, outputFullPath);
    }

    public override async Task DownloadSchemaAsync()
    {
        if (Config == null)
        {
            throw new CommandException.ConfigurationRequired("download-schema");
        }

        s_logBeginDownloadSchema(_logger, Config.Dialect);
        await _schemaDownloader.ExecuteAsync();
        s_logCompleteDownloadSchema(_logger, Config.Dialect);
    }

    public override async Task ComputeChangesAsync(string? outputPath, FileExistsAction fileExistsAction = FileExistsAction.Error)
    {
        if (Config == null)
        {
            throw new CommandException.ConfigurationRequired("compute-changes");
        }

        s_logBeginComputeChanges(_logger, Config.Dialect);
        await _changeComputer.ExecuteAsync(outputPath, fileExistsAction);
        s_logCompleteComputeChanges(_logger, Config.Dialect);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Parsing {Dialect} definition from file system in '{RootDirectory}'.")]
    private static partial void s_logBeginParseDefinition(ILogger logger, SqlDialect dialect, string rootDirectory);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "{Dialect} definition parsed and saved to '{OutputFullPath}'.")]
    private static partial void s_logCompleteParseDefinition(ILogger logger, SqlDialect dialect, string outputFullPath);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Downloading {Dialect} schema...")]
    private static partial void s_logBeginDownloadSchema(ILogger logger, SqlDialect dialect);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "{Dialect} schema download completed.")]
    private static partial void s_logCompleteDownloadSchema(ILogger logger, SqlDialect dialect);

    [LoggerMessage(EventId = 5, Level = LogLevel.Information, Message = "Computing changes for {Dialect} schema...")]
    private static partial void s_logBeginComputeChanges(ILogger logger, SqlDialect dialect);

    [LoggerMessage(EventId = 6, Level = LogLevel.Information, Message = "{Dialect} schema changes computed.")]
    private static partial void s_logCompleteComputeChanges(ILogger logger, SqlDialect dialect);
}
