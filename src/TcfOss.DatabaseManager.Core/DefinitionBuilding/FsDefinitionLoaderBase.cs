using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements;

namespace TcfOss.DatabaseManager.Core.DefinitionBuilding;

public abstract partial class FsDefinitionLoaderBase<TDefinitionBuilder, TDefinition, TConfig, TSchemaMapping>(
    TConfig config,
    IReadSchemaMapFiles fileLoader,
    IParseText textParser,
    SourceManager sourceManager,
    IFunctionNameProvider functionNameProvider,
    ILoggerFactory loggerFactory) : ILoadFsDefinition<TDefinition>
    where TDefinitionBuilder : DefinitionBuilder<TDefinition, TConfig, TSchemaMapping>
    where TConfig : ConfigWithSchemaMapsBase<TSchemaMapping>
    where TSchemaMapping : ISchemaMapping
{
    protected TConfig Config { get; } = config;
    protected IReadSchemaMapFiles FileLoader { get; } = fileLoader;
    protected IParseText TextParser { get; } = textParser;
    protected SourceManager SourceManager { get; } = sourceManager;
    protected IFunctionNameProvider FunctionNameProvider { get; } = functionNameProvider;
    protected ILoggerFactory LoggerFactory { get; } = loggerFactory;
    protected ILogger _logger => LoggerFactory.CreateLogger(GetType());

    protected abstract TDefinitionBuilder GetBuilder(bool relaxed);
    protected virtual TDefinition GetSortedDefinition(TDefinition definition)
    {
        return definition;
    }

    public TDefinition LoadDefinition(bool relaxed)
    {
        TDefinitionBuilder builder = GetBuilder(relaxed);

        var parseResults = new ConcurrentBag<(DefinitionFileInfoWithSchema FileInfo, SqlValueList<Statement> Statements, int SourceId)>();
        var parseError = new ConcurrentQueue<Exception>();

        var cancellationTokenSource = new CancellationTokenSource();
        var parallelOptions = new ParallelOptions { CancellationToken = cancellationTokenSource.Token, MaxDegreeOfParallelism = Environment.ProcessorCount };

        try
        {
            Parallel.ForEach(FileLoader.GetFilesFlat(), parallelOptions, fileInfo =>
            {
                try
                {
                    parallelOptions.CancellationToken.ThrowIfCancellationRequested();
                    int sourceId = SourceManager.RegisterFileSource(fileInfo.FullPath);
                    SqlValueList<Statement> stmts = TextParser.ParseText(fileInfo.Text, fileInfo.RelativePath, sourceId);
                    parseResults.Add((fileInfo, stmts, sourceId));
                }
                catch (LexException lexEx)
                {
                    var wrapped = new LexException.WithText(lexEx, fileInfo.RelativePath, fileInfo.Text);
                    parseError.Enqueue(wrapped);
                    cancellationTokenSource.Cancel();
                }
                catch (ParseException parseEx)
                {
                    var wrapped = new ParseException.WithText(parseEx, fileInfo.RelativePath, fileInfo.Text);
                    parseError.Enqueue(wrapped);
                    cancellationTokenSource.Cancel();
                }
                catch (Exception ex)
                {
                    parseError.Enqueue(ex);
                    cancellationTokenSource.Cancel();
                }
            });
        }
        catch (OperationCanceledException) when (cancellationTokenSource.IsCancellationRequested)
        {
            // fall through to rethrow below with detailed context
        }

        if (parseError.TryDequeue(out Exception? firstError))
        {
            throw firstError;
        }

        // Apply parsed results sequentially to the builder to avoid thread-safety issues
        var filesLoaded = new HashSet<string>();
        foreach ((DefinitionFileInfoWithSchema fileInfo, SqlValueList<Statement> statements, int sourceId) in parseResults)
        {
            if (!filesLoaded.Add(fileInfo.FullPath))
            {
                throw new ConfigurationException.OverlappingSchemas(fileInfo.FullPath);
            }

            s_processingStatementsFromFile(_logger, fileInfo.FullPath, fileInfo.SchemaId);
            builder.ProcessStatements(statements, fileInfo.SchemaId, sourceId);
        }

        s_finishedParsingFiles(_logger);

        TDefinition definition = builder.ToDefinition();
        s_logParsedDefinition(_logger, new LogDelegateSerializationWrapper<TDefinition>(definition, _logger.IsEnabled(LogLevel.Trace), GetSortedDefinition));

        return definition;
    }


    [LoggerMessage(EventId = 0, Level = LogLevel.Debug, Message = "Processing statements from file '{FullPath}' for schema '{SchemaId}'...")]
    private static partial void s_processingStatementsFromFile(ILogger logger, string fullPath, string schemaId);

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Finished parsing files. Constructing definition...")]
    private static partial void s_finishedParsingFiles(ILogger logger);

    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "Parsed definition from files: {ParsedDefinition}")]
    private static partial void s_logParsedDefinition(ILogger logger, LogDelegateSerializationWrapper<TDefinition> parsedDefinition);
}
