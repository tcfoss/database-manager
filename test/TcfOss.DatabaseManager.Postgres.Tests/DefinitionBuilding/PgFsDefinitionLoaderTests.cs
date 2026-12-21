using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Tests.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;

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

    private static PgFsDefinitionLoader GetLoader(
        string? bookOverride = null,
        string? contributorOverride = null,
        string? bookAuthorsOverride = null,
        string? usersOverride = null,
        string? rentalsOverride = null)
    {
        var loggerFactory = new LoggerFactory();
        var fileLoaderLogger = loggerFactory.CreateLogger<DefinitionFileLoader<PgSchemaMapping>>();
        var config = PgTestConfig.GetTestConfig();
        var fileLoader = new FakeFileLoader<PgSchemaMapping>(config, fileLoaderLogger, s_files, (x) => GetText(x, bookOverride, contributorOverride, bookAuthorsOverride, usersOverride, rentalsOverride));
        var textParser = new TextParser(new PgLexer(), new PgParser());

        return new PgFsDefinitionLoader(config, fileLoader, textParser, new SourceManager(), new PgFunctionNameProvider(), loggerFactory);
    }

    private static readonly List<string> s_files =
    [
        "/fake/path/to/schema1/books.sql",
        "/fake/path/to/schema1/contributors.sql",
        "/fake/path/to/schema1/book_authors.sql",
        "/fake/path/to/schema2/subdir/users.sql",
        "/fake/path/to/schema2/rentals.sql",
    ];

    private const string BookText = @"
        CREATE TABLE books (
            book_id INT NOT NULL GENERATED ALWAYS AS IDENTITY,
            title VARCHAR(255) NOT NULL,
            published_date DATE,
            CONSTRAINT pk_books PRIMARY KEY (book_id)
        );
    ";

    private const string ContributorText = @"
        CREATE TABLE contributors (
            contributor_id INT NOT NULL GENERATED ALWAYS AS IDENTITY,
            name VARCHAR(255) NOT NULL,
            CONSTRAINT pk_contributors PRIMARY KEY (contributor_id)
        );
    ";

    private const string BookAuthorsText = @"
        CREATE TABLE book_authors (
            book_id INT NOT NULL,
            contributor_id INT NOT NULL,
            CONSTRAINT pk_book_authors PRIMARY KEY (book_id, contributor_id),
            CONSTRAINT fk_book_authors_book_id FOREIGN KEY (book_id) REFERENCES schema1.books(book_id),
            CONSTRAINT fk_book_authors_contributor_id FOREIGN KEY (contributor_id) REFERENCES schema1.contributors(contributor_id)
        );

        CREATE INDEX idx_book_authors_contributor_id ON schema1.book_authors (contributor_id);
    ";

    private const string UsersText = @"
        CREATE TABLE users (
            user_id INT NOT NULL GENERATED ALWAYS AS IDENTITY,
            username VARCHAR(100) NOT NULL,
            email VARCHAR(255) NOT NULL,
            CONSTRAINT pk_users PRIMARY KEY (user_id),
            CONSTRAINT uc_users_email UNIQUE (email),
            CONSTRAINT uc_users_username UNIQUE (username)
        );
    ";

    private const string RentalsText = @"
        CREATE TABLE rentals (
            rental_id INT NOT NULL GENERATED ALWAYS AS IDENTITY,
            user_id INT NOT NULL,
            book_id INT NOT NULL,
            rental_date DATE NOT NULL,
            return_date DATE,
            CONSTRAINT pk_rentals PRIMARY KEY (rental_id),
            CONSTRAINT fk_rentals_user_id FOREIGN KEY (user_id) REFERENCES schema2.users(user_id),
            CONSTRAINT fk_rentals_book_id FOREIGN KEY (book_id) REFERENCES schema1.books(book_id)
        );

        CREATE INDEX idx_rentals_user_id ON schema2.rentals (user_id);
        CREATE INDEX idx_rentals_book_id ON schema2.rentals (book_id);
    ";

    private static string GetText(
        string filePath,
        string? bookOverride = null,
        string? contributorOverride = null,
        string? bookAuthorsOverride = null,
        string? usersOverride = null,
        string? rentalsOverride = null
    )
    {
        return filePath switch
        {
            "/fake/path/to/schema1/books.sql" => bookOverride ?? BookText,
            "/fake/path/to/schema1/contributors.sql" => contributorOverride ?? ContributorText,
            "/fake/path/to/schema1/book_authors.sql" => bookAuthorsOverride ?? BookAuthorsText,
            "/fake/path/to/schema2/subdir/users.sql" => usersOverride ?? UsersText,
            "/fake/path/to/schema2/rentals.sql" => rentalsOverride ?? RentalsText,
            _ => throw new ArgumentException($"Unexpected file path: {filePath}"),
        };
    }
}
