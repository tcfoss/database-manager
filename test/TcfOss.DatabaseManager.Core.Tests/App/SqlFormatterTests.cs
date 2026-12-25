using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Lexing;
using TcfOss.DatabaseManager.Core.Parsing;

namespace TcfOss.DatabaseManager.Core.Tests.App;

public class SqlFormatterTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("/missing-definition.json")]
    public void FormatSql_WithoutDefinitionSupport_FormatsWithoutWarning(string? definitionFile)
    {
        var config = new GenericConfig
        {
            ProjectDirectory = "/project",
            Catalog = new CatalogIdentifier("def"),
            DatabaseAvailable = false,
            ValidationSettings = new ValidationSettings()
        };
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/input.sql", new MockFileData("select 1"));
        var logger = new TestLogger<SqlFormatter<GenericConfig>>();
        var formatter = new SqlFormatter<GenericConfig>(
            config,
            new FileWriter(fileSystem, new TestLogger<FileWriter>()),
            new TextParser(new GenericLexer(), new Parser()),
            new FunctionNameProvider(),
            fileSystem,
            logger);

        formatter.FormatSql(["/input.sql"], "formatted-{fileName}.sql", definitionFile: definitionFile);

        Assert.Equal($"SELECT{Environment.NewLine}    1;", fileSystem.GetFile("/formatted-input.sql").TextContents);
        Assert.DoesNotContain(logger.Entries, entry => entry.Level >= LogLevel.Warning);
    }
}
