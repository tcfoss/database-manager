using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Tests.Fixtures;
using TcfOss.DatabaseManager.MySql.BuiltIn;
using TcfOss.DatabaseManager.MySql.Configuration;
using TcfOss.DatabaseManager.MySql.DatabaseObjects;
using TcfOss.DatabaseManager.MySql.DefinitionBuilding;
using TcfOss.DatabaseManager.MySql.Lexing;
using TcfOss.DatabaseManager.MySql.Parsing;
using TcfOss.DatabaseManager.MySql.Tests.Fixtures;

namespace TcfOss.DatabaseManager.MySql.Tests.App;

public class MySqlFormatterTests
{
    [Fact]
    public void FormatSql_DefinitionFileUsesInjectedFileSystem()
    {
        var config = TestConfig.GetMyTestConfig();
        var parser = new TextParser(new MyLexer(), new MyParser());
        var functionNames = new MyFunctionNameProvider();
        using var loggerFactory = new LoggerFactory();
        var sourceFileSystem = new MockFileSystem();
        sourceFileSystem.Initialize(MySimpleLibraryFsData.GetData());
        var sourceManager = new SourceManager();
        var sourceFileLoader = new DefinitionFileLoader<MySchemaMapping>(config, sourceFileSystem, NullLogger<DefinitionFileLoader<MySchemaMapping>>.Instance);
        var sourceLoader = new MyFsDefinitionLoader(config, sourceFileLoader, parser, sourceManager, functionNames, loggerFactory);
        var parsedDefinition = new ParsedDefinition<MyDefinition>
        {
            Version = new Version(1, 0),
            ParsedDate = DateTime.UtcNow,
            Definition = sourceLoader.LoadDefinition(relaxed: false),
            Sources = sourceManager
        };
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/definition.json", new MockFileData(Serialization.ToJson(parsedDefinition)));
        fileSystem.AddFile("/select.sql", new MockFileData("select book_id, title from books;"));
        var fileLoader = new DefinitionFileLoader<MySchemaMapping>(config, fileSystem, NullLogger<DefinitionFileLoader<MySchemaMapping>>.Instance);
        var loader = new MyFsDefinitionLoader(config, fileLoader, parser, new SourceManager(), functionNames, loggerFactory);
        var formatter = new SqlFormatter<MyConfig, MyDefinition>(
            config,
            new FileWriter(fileSystem, NullLogger<FileWriter>.Instance),
            parser,
            loader,
            functionNames,
            fileSystem,
            NullLogger<SqlFormatter<MyConfig, MyDefinition>>.Instance);

        formatter.FormatSql(["/select.sql"], null, definitionFile: "/definition.json");

        string formatted = fileSystem.GetFile("/select.sql").TextContents;
        Assert.Contains("`books`.`book_id`", formatted);
        Assert.Contains("`books`.`title`", formatted);
    }
}
