using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Tests.Fixtures;
using TcfOss.DatabaseManager.MySql.BuiltIn;
using TcfOss.DatabaseManager.MySql.Configuration;
using TcfOss.DatabaseManager.MySql.DefinitionBuilding;
using TcfOss.DatabaseManager.MySql.Lexing;
using TcfOss.DatabaseManager.MySql.Parsing;
using TcfOss.DatabaseManager.MySql.Tests.Fixtures;

namespace TcfOss.DatabaseManager.MySql.Tests.DefinitionBuilding;


public class MyFsDefinitionLoaderTests
{
    [Fact]
    public void ValidSchemaWorks()
    {
        var definitionLoader = GetLoader();

        var definition = definitionLoader.LoadDefinition(relaxed: false);

        Assert.NotNull(definition);

        Assert.Equal(5, definition.Tables.Count);

        var booksTable = definition.Tables.Values.Single(t => t.Name.Name == "books");
        Assert.Equal(3, booksTable.Columns.Count);
        Assert.NotNull(booksTable.PrimaryKey);

        var bookAuthorsTable = definition.Tables.Values.Single(t => t.Name.Name == "book_authors");
        Assert.Equal(2, bookAuthorsTable.Columns.Count);
        Assert.NotNull(bookAuthorsTable.PrimaryKey);
        Assert.Equal(2, bookAuthorsTable.ForeignKeys.Count);
    }

    [Fact]
    public void LexErrorThrows()
    {
        var invalidBookText = """
        CREATE TABLE books (
            book_id INT NOT NULL AUTO_INCREMENT,
            title VARCHAR(255) NOT NULL DEFAULT ',
            published_date DATE,
            PRIMARY KEY (book_id)
        );
        """;

        var definitionLoader = GetLoader(bookOverride: invalidBookText);

        var exception = Assert.Throws<LexException.WithText>(() => definitionLoader.LoadDefinition(relaxed: false));
        var expectedMessage = """
        Lexing Error: Unterminated string literal. (In file 'books.sql' at line 3, column 41)
            title VARCHAR(255) NOT NULL DEFAULT ',
                                                ^
        """;
        Assert.Equal(expectedMessage, exception.Message, ignoreLineEndingDifferences: true, ignoreWhiteSpaceDifferences: true);
    }

    [Fact]
    public void ParseErrorThrows()
    {
        var invalidBookText = """
        CREATE TABLE books (
            book_id INT NOT NULL AUTO_INCREMENT,
            title VARCHAR(255) NOT NULL,
            published_date DATE
            PRIMARY KEY (book_id)
        );
        """;
        var definitionLoader = GetLoader(bookOverride: invalidBookText);

        var exception = Assert.Throws<ParseException.WithText>(() => definitionLoader.LoadDefinition(relaxed: false));
        var expectedMessage = """
        Parse Error: Expected one of { ',' | ')' }. Found '('. (In file 'books.sql' at line 5, column 17)
            PRIMARY KEY (book_id)
                        ^
        """;
        Assert.Equal(expectedMessage, exception.Message, ignoreLineEndingDifferences: true);
    }

    private static MyFsDefinitionLoader GetLoader(
        string? bookOverride = null,
        string? contributorOverride = null,
        string? bookAuthorsOverride = null,
        string? usersOverride = null,
        string? rentalsOverride = null)
    {
        var loggerFactory = new LoggerFactory();
        var fileLoaderLogger = loggerFactory.CreateLogger<DefinitionFileLoader<MySchemaMapping>>();
        var fs = new MockFileSystem();
        fs.Initialize(MySimpleLibraryFsData.GetData(bookOverride, contributorOverride, bookAuthorsOverride, usersOverride, rentalsOverride));
        var config = TestConfig.GetMyTestConfig();
        var fileLoader = new DefinitionFileLoader<MySchemaMapping>(config, fs, fileLoaderLogger);
        var textParser = new TextParser(new MyLexer(), new MyParser());

        return new MyFsDefinitionLoader(config, fileLoader, textParser, new SourceManager(), new MyFunctionNameProvider(), loggerFactory);
    }
}
