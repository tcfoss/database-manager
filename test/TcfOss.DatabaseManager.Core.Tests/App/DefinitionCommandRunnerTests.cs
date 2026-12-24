using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.DefinitionMapping;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Lexing;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;

namespace TcfOss.DatabaseManager.Core.Tests.App;

public class DefinitionCommandRunnerTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public void ParseDefinition_PropagatesOptionsAndSerializesDefinition(bool includeMeta, bool includeRawText, bool includeSourceRef)
    {
        var (runner, loader, _, _, fileSystem) = CreateRunner();

        runner.ParseDefinition("/definition.json", relaxed: true, includeMeta: includeMeta,
            includeRawText: includeRawText, includeSourceRef: includeSourceRef);

        Assert.True(loader.Relaxed);
        JObject json = JObject.Parse(fileSystem.GetFile("/definition.json").TextContents);
        Assert.Equal(typeof(TestDefinition).Assembly.GetName().Version!.ToString(), (string?)json["Version"]);
        JObject definition = Assert.IsType<JObject>(json["Definition"]);
        Assert.Equal(includeMeta, definition.ContainsKey("Meta"));
        Assert.Equal(includeMeta, definition.ContainsKey("PreNonSql"));
        Assert.Equal(includeRawText, definition.ContainsKey("RawBodyText"));
        Assert.Equal(includeSourceRef, definition.ContainsKey("SourceRef"));
    }

    [Fact]
    public void ParseDefinition_HonorsFileExistsAction()
    {
        var (runner, _, _, _, fileSystem) = CreateRunner();
        fileSystem.AddFile("/definition.json", new MockFileData("existing"));

        Assert.Throws<CommandException.FileExists>(() => runner.ParseDefinition("/definition.json"));
        runner.ParseDefinition("/definition.json", fileExistsAction: FileExistsAction.Skip);

        Assert.Equal("existing", fileSystem.GetFile("/definition.json").TextContents);
    }

    [Fact]
    public async Task DownloadSchema_DelegatesAndPropagatesFailure()
    {
        var (runner, _, downloader, _, _) = CreateRunner();
        await runner.DownloadSchemaAsync();
        Assert.Equal(1, downloader.Calls);

        var failure = new InvalidOperationException("download failed");
        downloader.Failure = failure;
        var actual = await Assert.ThrowsAsync<InvalidOperationException>(runner.DownloadSchemaAsync);
        Assert.Same(failure, actual);
    }

    [Fact]
    public async Task ComputeChanges_ForwardsArguments()
    {
        var (runner, _, _, computer, _) = CreateRunner();

        await runner.ComputeChangesAsync("/changes.sql", FileExistsAction.Rename);

        Assert.Equal("/changes.sql", computer.OutputPath);
        Assert.Equal(FileExistsAction.Rename, computer.FileExistsAction);
    }

    private static (CommandRunner<ConfigBase, TestDefinition> Runner, TestDefinitionLoader Loader,
        TestDownloader Downloader, TestChangeComputer Computer, MockFileSystem FileSystem) CreateRunner()
    {
        var config = new ConfigBase
        {
            ProjectDirectory = "/project",
            Catalog = new CatalogIdentifier("def"),
            DatabaseAvailable = false,
            ValidationSettings = new ValidationSettings()
        };
        var fileSystem = new MockFileSystem();
        var writer = new FileWriter(fileSystem, NullLogger<FileWriter>.Instance);
        var parser = new Parser();
        var lexer = new GenericLexer();
        var formatter = new SqlFormatter<ConfigBase>(config, writer, new TextParser(lexer, parser),
            new FunctionNameProvider(), fileSystem, NullLogger<SqlFormatter<ConfigBase>>.Instance);
        var loader = new TestDefinitionLoader();
        var downloader = new TestDownloader();
        var computer = new TestChangeComputer();
        var runner = new CommandRunner<ConfigBase, TestDefinition>(config, lexer, parser, formatter, loader,
            downloader, writer, computer, new SourceManager(), fileSystem, NullLogger<CommandRunner<ConfigBase, TestDefinition>>.Instance);
        return (runner, loader, downloader, computer, fileSystem);
    }

    private sealed class TestDefinition
    {
        public MetaData Meta { get; } = new();
        public NonSql PreNonSql { get; } = new NonSql.Spaces(1);
        public string RawBodyText { get; } = "body";
        public SourceRef? SourceRef { get; } = new SourceRef(0, 1, 2);
    }

    private sealed class TestDefinitionLoader : ILoadFsDefinition<TestDefinition>
    {
        public bool Relaxed { get; private set; }

        public TestDefinition LoadDefinition(bool relaxed)
        {
            Relaxed = relaxed;
            return new TestDefinition();
        }
    }

    private sealed class TestDownloader : IDownloadSchema
    {
        public int Calls { get; private set; }
        public Exception? Failure { get; set; }

        public Task ExecuteAsync()
        {
            Calls++;
            return Failure == null ? Task.CompletedTask : Task.FromException(Failure);
        }
    }

    private sealed class TestChangeComputer : IComputeChanges
    {
        public string? OutputPath { get; private set; }
        public FileExistsAction FileExistsAction { get; private set; }

        public Task ExecuteAsync(string? outputFilePath, FileExistsAction fileExistsAction, CancellationToken cancellationToken = default)
        {
            OutputPath = outputFilePath;
            FileExistsAction = fileExistsAction;
            return Task.CompletedTask;
        }
    }
}
