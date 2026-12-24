using System.IO.Abstractions;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;

namespace TcfOss.DatabaseManager.Core.App;

public partial class SqlFormatter<TConfig>(
    TConfig config,
    IWriteFiles fileWriter,
    IParseText textParser,
    IFunctionNameProvider functionNameProvider,
    IFileSystem fileSystem,
    ILogger<SqlFormatter<TConfig>> logger)
    : IFormatSqlFiles
    where TConfig : ConfigBase
{
    protected TConfig Config { get; } = config;
    private IWriteFiles FileWriter { get; } = fileWriter;
    private IParseText TextParser { get; } = textParser;
    private IFunctionNameProvider FunctionNameProvider { get; } = functionNameProvider;
    private readonly ILogger<SqlFormatter<TConfig>> _logger = logger;
    protected IFileSystem FileSystem { get; } = fileSystem;

    /// <summary>
    /// Format the specified files. Warning: the existance of paths should be verified prior to
    /// calling this function.
    /// </summary>
    public void FormatSql(string[] files, string? outputPattern, bool noBackup = false, bool relaxed = true, FileExistsAction fileExistsAction = FileExistsAction.Overwrite, string? definitionFile = null)
    {
        PseudoTableSet? pseudoTableSet = GetPseudoTableSet(relaxed, definitionFile);

        foreach (string f in files)
        {
            using var formatter = new Formatter(Config, TextParser, FunctionNameProvider, pseudoTableSet?.CloneExternalOnly());

            string fullPath = FileSystem.Path.GetFullPath(f);
            string fileDir = FileSystem.Path.GetDirectoryName(fullPath)!;

            string rawText = FileSystem.File.ReadAllText(fullPath);
            string formatted = formatter.GetFormatted(rawText);

            string outputPath;
            if (outputPattern != null)
            {
                string baseName = FileSystem.Path.GetFileNameWithoutExtension(f);
                outputPath = FileSystem.Path.Combine(fileDir, outputPattern.Replace("{fileName}", baseName));
            }
            else
            {
                outputPath = fullPath;
                if (noBackup)
                {
                    s_logOverwritingFileWithoutBackup(_logger, outputPath, rawText, null);
                    FileSystem.File.Delete(outputPath);
                }
                else if (FileSystem.File.Exists(outputPath))
                {
                    FileWriter.RenameExistingFile(outputPath);
                }
            }

            FileWriter.WriteTextToFile(outputPath, formatted, fileExistsAction);
        }
    }

    protected virtual PseudoTableSet? GetPseudoTableSet(bool relaxed, string? definitionFile = null)
    {
        return null;
    }

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Overwriting file without backup: {FilePath}\n{Body}")]
    private static partial void s_logOverwritingFileWithoutBackup(ILogger logger, string filePath, string body, Exception? ex);
}

public partial class SqlFormatter<TConfig, TDefinition>(
    TConfig config,
    IWriteFiles fileWriter,
    IParseText textParser,
    ILoadFsDefinition<TDefinition> fsDefinitionLoader,
    IFunctionNameProvider functionNameProvider,
    IFileSystem fileSystem,
    ILogger<SqlFormatter<TConfig, TDefinition>> logger)
    : SqlFormatter<TConfig>(config, fileWriter, textParser, functionNameProvider, fileSystem, logger)
    where TConfig : ConfigBase
    where TDefinition : class, IHavePseudoTables
{
    private readonly ILoadFsDefinition<TDefinition> _fsDefinitionLoader = fsDefinitionLoader;
    private readonly ILogger<SqlFormatter<TConfig, TDefinition>> _logger = logger;

    protected override PseudoTableSet? GetPseudoTableSet(bool relaxed, string? definitionFile = null)
    {
        try
        {
            TDefinition definition = definitionFile != null
                ? Serialization.FromJson<ParsedDefinition<TDefinition>>(FileSystem.File.ReadAllText(definitionFile)).Definition
                : _fsDefinitionLoader.LoadDefinition(relaxed: relaxed);
            return definition.ToPseudoTableSet(Config.SchemaNames.First());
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
