using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Tests.Fixtures;
using TcfOss.DatabaseManager.Postgres.App;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;
using TcfOss.DatabaseManager.Postgres.Tests.Fixtures;

namespace TcfOss.DatabaseManager.Postgres.Tests.App;

public class PgSqlFormatterTests
{
    private static readonly TextParser s_textParser = new(new PgLexer(), new PgParser());
    private static readonly IFunctionNameProvider s_functionProvider = new PgFunctionNameProvider();

    [Fact]
    public void FormatFileWorks()
    {
        var (formatter, _, fs) = GetFormatter(null);
        string booksPath = "/fake/path/to/schema1/books.sql";
        formatter.FormatSql([booksPath], null);

        string formatted = """

        CREATE TABLE "books"
        (
            "book_id" INT NOT NULL GENERATED ALWAYS AS IDENTITY,
            "title" VARCHAR(255) NOT NULL,
            "published_date" DATE,
            CONSTRAINT "pk_books" PRIMARY KEY ("book_id")
        );
        """;

        Assert.NotNull(fs.GetFile(booksPath));
        Assert.Equal(formatted, fs.GetFile(booksPath).TextContents);
    }

    [Fact]
    public void Format_Select_Table_NoDefinition()
    {
        var sql = """
        select book_id, title from books;
        """;

        var (formatter, writer, fs) = GetFormatter(null, loadDefinition: false);
        string selectPath = "/select.sql";
        writer.WriteTextToFile(selectPath, sql, FileExistsAction.Overwrite);

        formatter.FormatSql([selectPath], null, relaxed: false);

        var formattedSelect = """
        SELECT
            "book_id",
            "title"
        FROM "books";
        """;

        Assert.Equal(formattedSelect, fs.GetFile(selectPath).TextContents);
    }

    [Fact]
    public void Format_Select_View_NoDefinition()
    {
        var sql = """
        select book_id, name author_name from books_with_authors;
        """;

        var (formatter, writer, fs) = GetFormatter(null, loadDefinition: false);
        string selectPath = "/select.sql";
        writer.WriteTextToFile(selectPath, sql, FileExistsAction.Overwrite);

        formatter.FormatSql([selectPath], null, relaxed: false);

        var formattedSelect = """
        SELECT
            "book_id",
            "name" AS "author_name"
        FROM "books_with_authors";
        """;

        Assert.Equal(formattedSelect, fs.GetFile(selectPath).TextContents);
    }

    [Fact]
    public void Format_Select_MaterializedView_NoDefinition()
    {
        var sql = """
        select book_id, return_date from books_with_rentals;
        """;

        var (formatter, writer, fs) = GetFormatter(null, loadDefinition: false);
        string selectPath = "/select.sql";
        writer.WriteTextToFile(selectPath, sql, FileExistsAction.Overwrite);

        formatter.FormatSql([selectPath], null, relaxed: false);

        var formattedSelect = """
        SELECT
            "book_id",
            "return_date"
        FROM "books_with_rentals";
        """;

        Assert.Equal(formattedSelect, fs.GetFile(selectPath).TextContents);
    }

    [Fact]
    public void Format_Select_Table_LoadedDefinition()
    {
        var sql = """
        select book_id, title from books;
        """;

        var (formatter, writer, fs) = GetFormatter(null);
        string selectPath = "/select.sql";
        writer.WriteTextToFile(selectPath, sql, FileExistsAction.Overwrite);

        formatter.FormatSql([selectPath], null, relaxed: false);

        var formattedSelect = """
        SELECT
            "books"."book_id",
            "books"."title"
        FROM "books";
        """;

        Assert.Equal(formattedSelect, fs.GetFile(selectPath).TextContents);
    }

    [Fact]
    public void Format_Select_View_LoadedDefinition()
    {
        var sql = """
        select book_id, name author_name from books_with_authors;
        """;

        var (formatter, writer, fs) = GetFormatter(null);
        string selectPath = "/select.sql";
        writer.WriteTextToFile(selectPath, sql, FileExistsAction.Overwrite);

        formatter.FormatSql([selectPath], null, relaxed: false);

        var formattedSelect = """
        SELECT
            "books_with_authors"."book_id",
            "books_with_authors"."name" AS "author_name"
        FROM "books_with_authors";
        """;

        Assert.Equal(formattedSelect, fs.GetFile(selectPath).TextContents);
    }

    [Fact]
    public void Format_Select_MaterializedView_LoadedDefinition()
    {
        var sql = """
        select book_id, return_date from books_with_rentals;
        """;

        var (formatter, writer, fs) = GetFormatter(null);
        string selectPath = "/select.sql";
        writer.WriteTextToFile(selectPath, sql, FileExistsAction.Overwrite);

        formatter.FormatSql([selectPath], null, relaxed: false);

        var formattedSelect = """
        SELECT
            "books_with_rentals"."book_id",
            "books_with_rentals"."return_date"
        FROM "books_with_rentals";
        """;

        Assert.Equal(formattedSelect, fs.GetFile(selectPath).TextContents);
    }

    private static (PgSqlFormatter Formatter, FileWriter Writer, MockFileSystem FileSystem) GetFormatter(PgConfig? config, string? definitionText = null, bool loadDefinition = true)
    {
        config ??= PgTestConfig.GetTestConfig();

        var fs = new MockFileSystem();
        if (loadDefinition)
        {
            fs.Initialize(PgSimpleLibraryFsData.GetData());
        }
        if (definitionText != null)
        {
            fs.AddFile("definition.json", new MockFileData(definitionText));
        }

        var writer = new FileWriter(fs, NullLogger<FileWriter>.Instance);

        var fileLoader = new DefinitionFileLoader<PgSchemaMapping>(config, fs, NullLogger<DefinitionFileLoader<PgSchemaMapping>>.Instance);

        return (new PgSqlFormatter(
            config,
            writer,
            s_textParser,
            s_functionProvider,
            new PgFsDefinitionLoader(config, fileLoader, s_textParser, new SourceManager(), s_functionProvider, new LoggerFactory()),
            fs,
            NullLogger<PgSqlFormatter>.Instance
        ), writer, fs);
    }
}
