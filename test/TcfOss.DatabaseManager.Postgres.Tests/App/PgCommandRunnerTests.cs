using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Tests.Fixtures;
using TcfOss.DatabaseManager.Postgres.App;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;
using TcfOss.DatabaseManager.Postgres.Tests.Fixtures;

namespace TcfOss.DatabaseManager.Postgres.Tests.App;

public class PgCommandRunnerTests
{
    [Fact]
    public void ParseDefinition_BuildsAndSerializesPostgresDefinition()
    {
        var (runner, fileSystem, _) = CreateRunner();

        runner.ParseDefinition("/definition.json", includeSourceRef: true);

        var parsed = Serialization.FromJson<ParsedDefinition<PgDefinition>>(fileSystem.GetFile("/definition.json").TextContents);
        Assert.Equal(typeof(PgDefinition).Assembly.GetName().Version, parsed.Version);
        Assert.Contains(parsed.Definition.Tables.Values, table => table.Name.Name == "books");
        Assert.Contains(parsed.Definition.Views.Values, view => view.Name.Name == "books_with_authors");
    }

    [Fact]
    public async Task DownloadSchema_InvokesPostgresDownloader()
    {
        var (runner, _, downloader) = CreateRunner();

        await runner.DownloadSchemaAsync();

        Assert.True(downloader.Invoked);
    }

    [Fact]
    public void ParseDefinition_RelaxedModeRemainsUnsupported()
    {
        var (runner, fileSystem, _) = CreateRunner();

        Assert.Throws<NotSupportedException>(() => runner.ParseDefinition("/definition.json", relaxed: true));
        Assert.False(fileSystem.File.Exists("/definition.json"));
    }

    [Fact]
    public async Task ComputeChanges_ReportsNotImplemented()
    {
        var (runner, _, _) = CreateRunner();

        var exception = await Assert.ThrowsAsync<NotImplementedException>(() => runner.ComputeChangesAsync("/changes.sql"));
        Assert.Contains("PostgreSQL", exception.Message);
    }

    private static (CommandRunner<PgConfig, PgDefinition> Runner, MockFileSystem FileSystem,
        TestDownloader Downloader) CreateRunner()
    {
        var config = PgTestConfig.GetTestConfig();
        var fileSystem = new MockFileSystem();
        fileSystem.Initialize(PgSimpleLibraryFsData.GetData());
        var parser = new PgParser();
        var lexer = new PgLexer();
        var textParser = new TextParser(lexer, parser);
        var functions = new PgFunctionNameProvider();
        var sourceManager = new SourceManager();
        var fileLoader = new DefinitionFileLoader<PgSchemaMapping>(config, fileSystem, NullLogger<DefinitionFileLoader<PgSchemaMapping>>.Instance);
        var fsLoader = new PgFsDefinitionLoader(config, fileLoader, textParser, sourceManager, functions, new LoggerFactory());
        var writer = new FileWriter(fileSystem, NullLogger<FileWriter>.Instance);
        var formatter = new SqlFormatter<PgConfig, PgDefinition>(config, writer, textParser, fsLoader,
            functions, fileSystem, NullLogger<SqlFormatter<PgConfig, PgDefinition>>.Instance);
        var downloader = new TestDownloader();
        var runner = new CommandRunner<PgConfig, PgDefinition>(config, lexer, parser, formatter, fsLoader,
            downloader, writer, new PgChangeComputer(), sourceManager, fileSystem,
            NullLogger<CommandRunner<PgConfig, PgDefinition>>.Instance);
        return (runner, fileSystem, downloader);
    }

    private sealed class TestDownloader : IDownloadSchema
    {
        public bool Invoked { get; private set; }

        public Task ExecuteAsync()
        {
            Invoked = true;
            return Task.CompletedTask;
        }
    }
}
