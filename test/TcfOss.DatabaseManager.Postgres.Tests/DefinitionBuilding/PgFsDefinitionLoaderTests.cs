using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Tests;
using TcfOss.DatabaseManager.Core.Tests.Fixtures;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;
using TcfOss.DatabaseManager.Postgres.Tests.Fixtures;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgFsDefinitionLoaderTests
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
    public void LoadDefinition_DebugLogSerializesDefinitionWithBaseSorting()
    {
        const string prefix = "Parsed definition from files: ";
        var logger = new TestLogger();
        using var loggerFactory = LoggerFactory.Create(builder =>
            builder.SetMinimumLevel(LogLevel.Debug).AddProvider(new TestLoggerProvider(logger)));
        var definitionLoader = GetLoader(loggerFactory: loggerFactory);

        var definition = definitionLoader.LoadDefinition(relaxed: false);

        var log = Assert.Single(logger.Entries, entry =>
            entry.Level == LogLevel.Debug && entry.Message.StartsWith(prefix, StringComparison.Ordinal));
        Assert.Contains(definition.Views.Values, view => view.Name.Name == "books_with_authors");
        string expected = Serialization.ToJson(definition, new SerializationSettings { OmitRawText = true, OmitSourceRef = true });
        Assert.Equal(expected, log.Message[prefix.Length..]);
    }

    [Fact]
    public void RelaxedModeThrowsNotSupportedException()
    {
        var definitionLoader = GetLoader();

        Assert.Throws<NotSupportedException>(() => definitionLoader.LoadDefinition(relaxed: true));
    }

    [Fact]
    public void LexErrorThrows()
    {
        var invalidBookText = """
        CREATE TABLE books (
            book_id INT NOT NULL GENERATED ALWAYS AS IDENTITY,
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
            book_id INT NOT NULL GENERATED ALWAYS AS IDENTITY,
            title VARCHAR(255) NOT NULL,
            published_date DATE
            CONSTRAINT pk_books PRIMARY KEY (book_id)
        );
        """;
        var definitionLoader = GetLoader(bookOverride: invalidBookText);

        var exception = Assert.Throws<ParseException.WithText>(() => definitionLoader.LoadDefinition(relaxed: false));
        var expectedMessage = """
        Parse Error: Expected one of { ',' | ')' }. Found '('. (In file 'books.sql' at line 5, column 37)
            CONSTRAINT pk_books PRIMARY KEY (book_id)
                                            ^
        """;
        Assert.Equal(expectedMessage, exception.Message, ignoreLineEndingDifferences: true);
    }

    [Fact]
    public void OverlappingSchemaMappingsThrow()
    {
        var config = PgTestConfig.GetTestConfig();
        var mappings = config.Schemas.ToArray();
        config.Schemas[mappings[1].Key] = mappings[1].Value with { RootPath = mappings[0].Value.RootPath };
        var fileSystem = new MockFileSystem();
        string filePath = $"{mappings[0].Value.RootPath}/books.sql";
        fileSystem.AddFile(filePath, new MockFileData("CREATE TABLE books (id INT);"));
        var definitionLoader = GetLoader(config: config, fileSystem: fileSystem);

        var exception = Assert.Throws<ConfigurationException.OverlappingSchemas>(() => definitionLoader.LoadDefinition(relaxed: false));

        Assert.Contains(filePath, exception.Message);
    }

    private static PgFsDefinitionLoader GetLoader(
        string? bookOverride = null,
        string? contributorOverride = null,
        string? bookAuthorsOverride = null,
        string? usersOverride = null,
        string? rentalsOverride = null,
        PgConfig? config = null,
        MockFileSystem? fileSystem = null,
        ILoggerFactory? loggerFactory = null)
    {
        loggerFactory ??= new LoggerFactory();
        var fileLoaderLogger = loggerFactory.CreateLogger<DefinitionFileLoader<PgSchemaMapping>>();
        config ??= PgTestConfig.GetTestConfig();
        if (fileSystem == null)
        {
            fileSystem = new MockFileSystem();
            fileSystem.Initialize(PgSimpleLibraryFsData.GetData(bookOverride, contributorOverride, bookAuthorsOverride, usersOverride, rentalsOverride));
        }
        var fileLoader = new DefinitionFileLoader<PgSchemaMapping>(config, fileSystem, fileLoaderLogger);
        var textParser = new TextParser(new PgLexer(), new PgParser());

        return new PgFsDefinitionLoader(config, fileLoader, textParser, new SourceManager(), new PgFunctionNameProvider(), loggerFactory);
    }

    private sealed class TestLoggerProvider(TestLogger logger) : ILoggerProvider
    {
        private readonly TestLogger _logger = logger;

        public ILogger CreateLogger(string categoryName)
        {
            return _logger;
        }

        public void Dispose()
        {
        }
    }
}
