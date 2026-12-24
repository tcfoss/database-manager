using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Lexing;
using TcfOss.DatabaseManager.Core.Lexing.Tokens;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements;

namespace TcfOss.DatabaseManager.Core.Tests.App;

public class CommandRunnerTests
{
    [Fact]
    public void ParseFiles_UsesInjectedParserAndWritesEachNamedOutput()
    {
        var lexer = new RecordingLexer();
        var parser = new RecordingParser();
        var (runner, fileSystem) = CreateRunner(lexer, parser);
        string firstPath = Path.Combine("inputs", "widgets.sql");
        string firstSql = "SELECT widget_id FROM inventory;";
        string secondSql = "SELECT order_id FROM orders; SELECT price FROM orders;";
        fileSystem.AddFile(Path.GetFullPath(firstPath), new MockFileData(firstSql));
        fileSystem.AddFile("/inputs/orders.sql", new MockFileData(secondSql));
        fileSystem.AddDirectory("/output");

        runner.ParseFiles([firstPath, "/inputs/orders.sql"], "/output/{fileName}.parsed.json");

        Assert.Equal([firstSql, secondSql], lexer.Inputs);
        Assert.Equal(2, parser.Calls);
        JArray first = JArray.Parse(fileSystem.GetFile("/output/widgets.parsed.json").TextContents);
        JArray second = JArray.Parse(fileSystem.GetFile("/output/orders.parsed.json").TextContents);
        Assert.Single(first);
        Assert.Equal(2, second.Count);
        Assert.All(first.Concat(second), statement =>
            Assert.Contains("TcfOss.DatabaseManager.Core.Statements.Select", (string?)statement["$type"]));
        Assert.Contains("widget_id", first.ToString());
        Assert.Contains("order_id", second.ToString());
        Assert.Contains("price", second.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParseFiles_ControlsMetadataAndComments(bool includeMeta)
    {
        var (runner, fileSystem) = CreateRunner();
        fileSystem.AddFile("/input.sql", new MockFileData("-- leading comment\nSELECT id FROM widgets;"));

        runner.ParseFiles(["/input.sql"], "/output.json", includeMeta: includeMeta);

        string text = fileSystem.GetFile("/output.json").TextContents;
        var statement = Assert.IsType<JObject>(Assert.Single(JArray.Parse(text)));
        Assert.Equal(includeMeta, statement.ContainsKey("Meta"));
        Assert.Equal(includeMeta, text.Contains("leading comment", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(FileExistsAction.Skip)]
    [InlineData(FileExistsAction.Overwrite)]
    [InlineData(FileExistsAction.Rename)]
    [InlineData(FileExistsAction.Error)]
    public void ParseFiles_HonorsExistingFilePolicy(FileExistsAction? action)
    {
        var (runner, fileSystem) = CreateRunner();
        fileSystem.AddFile("/input.sql", new MockFileData("SELECT 1;"));
        fileSystem.AddFile("/input.json", new MockFileData("existing"));

        if (action == FileExistsAction.Error)
        {
            Assert.Throws<CommandException.FileExists>(() =>
                runner.ParseFiles(["/input.sql"], "/{fileName}.json", fileExistsAction: action.Value));
        }
        else if (action.HasValue)
        {
            runner.ParseFiles(["/input.sql"], "/{fileName}.json", fileExistsAction: action.Value);
        }
        else
        {
            runner.ParseFiles(["/input.sql"], "/{fileName}.json");
        }

        string output = fileSystem.GetFile("/input.json").TextContents;
        if (action is null or FileExistsAction.Skip or FileExistsAction.Error)
        {
            Assert.Equal("existing", output);
        }
        else
        {
            Assert.Single(JArray.Parse(output));
        }
        if (action == FileExistsAction.Rename)
        {
            Assert.Equal("existing", fileSystem.GetFile("/input.json.bak.1").TextContents);
        }
        else
        {
            Assert.False(fileSystem.File.Exists("/input.json.bak.1"));
        }
    }

    [Theory]
    [InlineData(true, "SELECT '")]
    [InlineData(false, "SELECT 1 SELECT 2")]
    public void ParseFiles_WrapsErrorsWithFileAndText(bool lexError, string sql)
    {
        var (runner, fileSystem) = CreateRunner();
        fileSystem.AddFile("/invalid.sql", new MockFileData(sql));

        Exception exception = lexError
            ? Assert.Throws<LexException.WithText>(() => runner.ParseFiles(["/invalid.sql"], "/output.json"))
            : Assert.Throws<ParseException.WithText>(() => runner.ParseFiles(["/invalid.sql"], "/output.json"));

        Assert.Contains("/invalid.sql", exception.Message);
        Assert.Contains(sql, exception.Message);
        Assert.False(fileSystem.File.Exists("/output.json"));
    }

    [Fact]
    public void ParseFiles_MissingInputThrows()
    {
        var (runner, fileSystem) = CreateRunner();

        Assert.Throws<FileNotFoundException>(() => runner.ParseFiles(["/missing.sql"], "/output.json"));

        Assert.False(fileSystem.File.Exists("/output.json"));
    }

    [Fact]
    public void ParseDefinitionThrows()
    {
        var config = GetConfig();
        (FileWriter writer, SqlFormatter<ConfigBase> formatter, MockFileSystem fs) = GetFileWriterAndFormatter(config);
        var runner = new CommandRunner<ConfigBase>(config, new GenericLexer(), new Parser(), writer, formatter, fs);

        Assert.Throws<CommandException.SpecificDialectRequired>(() =>
        {
            runner.ParseDefinition("/tmp/output.json");
        });
    }

    [Fact]
    public async Task DownloadSchemaThrows()
    {
        var config = GetConfig();
        (FileWriter writer, SqlFormatter<ConfigBase> formatter, MockFileSystem fs) = GetFileWriterAndFormatter(config);
        var runner = new CommandRunner<ConfigBase>(config, new GenericLexer(), new Parser(), writer, formatter, fs);

        await Assert.ThrowsAsync<CommandException.SpecificDialectRequired>(async () =>
        {
            await runner.DownloadSchemaAsync();
        });
    }

    [Fact]
    public async Task ComputeChangesThrows()
    {
        var config = GetConfig();
        (FileWriter writer, SqlFormatter<ConfigBase> formatter, MockFileSystem fs) = GetFileWriterAndFormatter(config);
        var runner = new CommandRunner<ConfigBase>(config, new GenericLexer(), new Parser(), writer, formatter, fs);

        await Assert.ThrowsAsync<CommandException.SpecificDialectRequired>(async () =>
        {
            await runner.ComputeChangesAsync(null);
        });
    }

    private static (CommandRunner<ConfigBase> Runner, MockFileSystem FileSystem) CreateRunner(ILexer? lexer = null, IParser? parser = null)
    {
        var config = GetConfig();
        var (writer, formatter, fileSystem) = GetFileWriterAndFormatter(config);
        var runner = new CommandRunner<ConfigBase>(config, lexer ?? new GenericLexer(), parser ?? new Parser(), writer, formatter, fileSystem);
        return (runner, fileSystem);
    }

    private static ConfigBase GetConfig()
    {
        return new ConfigBase()
        {
            ProjectDirectory = "/tmp/project",
            Catalog = new CatalogIdentifier("TestCatalog"),
            Dialect = SqlDialect.Generic,
            QuoteStyle = QuoteStyle.Ansi,
            ValidationSettings = new ValidationSettings(),
            DatabaseAvailable = false
        };
    }

    private static (FileWriter writer, SqlFormatter<ConfigBase> formatter, MockFileSystem fileSystem) GetFileWriterAndFormatter(ConfigBase config)
    {
        var fs = new MockFileSystem();
        var writer = new FileWriter(fs, new LoggerFactory().CreateLogger<FileWriter>());
        var formatter = new SqlFormatter<ConfigBase>(
            config,
            writer,
            new TextParser(new Lexer<RunState>(), new Parser()),
            new FunctionNameProvider(),
            fs,
            new LoggerFactory().CreateLogger<SqlFormatter<ConfigBase>>());
        return (writer, formatter, fs);
    }

    private sealed class RecordingLexer : GenericLexer
    {
        public List<string> Inputs { get; } = [];

        public override List<Token> Tokenize(string sql)
        {
            Inputs.Add(sql);
            return base.Tokenize(sql);
        }
    }

    private sealed class RecordingParser : Parser
    {
        public int Calls { get; private set; }

        public override SqlValueList<Statement> Parse(Token[] tokens, int sourceId = 0)
        {
            Calls++;
            return base.Parse(tokens, sourceId);
        }
    }
}
