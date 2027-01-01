using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.MySql.App;
using TcfOss.DatabaseManager.MySql.BuiltIn;
using TcfOss.DatabaseManager.MySql.Configuration;
using TcfOss.DatabaseManager.MySql.DatabaseComms;
using TcfOss.DatabaseManager.MySql.DatabaseObjects;
using TcfOss.DatabaseManager.MySql.DefinitionBuilding;
using TcfOss.DatabaseManager.MySql.Lexing;
using TcfOss.DatabaseManager.MySql.Parsing;
using TcfOss.DatabaseManager.MySql.Tests.DatabaseComms;

namespace TcfOss.DatabaseManager.MySql.Tests.App;

public class MyCommandRunnerTests
{
    [Fact]
    public void ParseDefinition_NoConfig_Throws()
    {
        var runner = GetRunner();

        Assert.Throws<CommandException.ConfigurationRequired>(() =>
        {
            runner.ParseDefinition("/tmp/output.json");
        });
    }

    [Fact]
    public async Task DownloadSchema_NoConfig_Throws()
    {
        var runner = GetRunner();

        await Assert.ThrowsAsync<CommandException.ConfigurationRequired>(async () =>
        {
            await runner.DownloadSchemaAsync();
        });
    }

    [Fact]
    public async Task ComputeChanges_NoConfig_Throws()
    {
        var runner = GetRunner();

        await Assert.ThrowsAsync<CommandException.ConfigurationRequired>(async () =>
        {
            await runner.ComputeChangesAsync(null);
        });
    }

    // [Fact]
    // public async Task FormatSql_Test()
    // {
    //     var runner = GetRunner();

    //     var text = "SELECT * FROM my_table;";

    //     var f = await runner.FormatSql()
    // }

    private static CommandRunner<MyConfig, MyDefinition> GetRunner(MyConfig? config = null, MyConfig? configForRunner = null)
    {
        var factory = new LoggerFactory();
        config ??= GetConfig();

        var parser = new MyParser();
        var lexer = new MyLexer();
        var fs = new MockFileSystem();
        var textParser = new TextParser(lexer, parser);
        var reader = new DefinitionFileLoader<MySchemaMapping>(config, fs, factory.CreateLogger<DefinitionFileLoader<MySchemaMapping>>());
        var writer = new FileWriter(fs, factory.CreateLogger<FileWriter>());
        var contextFixture = new MyInfoSchemaContextFixture();
        var contextFactory = contextFixture.CreateFactory();

        var fsLoader = new MyFsDefinitionLoader(
            config,
            reader,
            textParser,
            new SourceManager(),
            new MyFunctionNameProvider(),
            factory
        );
        var dbLoader = new MyDbDefinitionLoader(
            config,
            new InfoSchemaRepo(config, contextFactory, new FakeRawEntityRetriever()),
            textParser,
            new MyFunctionNameProvider(),
            factory.CreateLogger<MyDbDefinitionLoader>()
        );
        var formatter = new SqlFormatter<MyConfig, MyDefinition>(
            config,
            writer,
            textParser,
            fsLoader,
            new MyFunctionNameProvider(),
            fs,
            factory.CreateLogger<SqlFormatter<MyConfig, MyDefinition>>());

        var fileWriter = new FileWriter(fs, factory.CreateLogger<FileWriter>());

        return new CommandRunner<MyConfig, MyDefinition>(
            configForRunner!,
            lexer,
            parser,
            formatter,
            fsLoader,
            new MyDownloadSchema(config, factory.CreateLogger<MyDownloadSchema>(), dbLoader, fileWriter, textParser, new MyFunctionNameProvider()),
            writer,
            new MyChangeComputer(config, writer, dbLoader, fsLoader, dbLoader, dbLoader, factory.CreateLogger<MyChangeComputer>()),
            new SourceManager(),
            fs,
            factory.CreateLogger<CommandRunner<MyConfig, MyDefinition>>());
    }

    private static MyConfig GetConfig()
    {
        return TestConfig.GetMyTestConfig();
    }
}
