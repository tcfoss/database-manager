using System.IO.Abstractions.TestingHelpers;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Tests;
using TcfOss.DatabaseManager.MySql.App;
using TcfOss.DatabaseManager.MySql.BuiltIn;
using TcfOss.DatabaseManager.MySql.Configuration;
using TcfOss.DatabaseManager.MySql.DatabaseComms;
using TcfOss.DatabaseManager.MySql.Lexing;
using TcfOss.DatabaseManager.MySql.Parsing;
using TcfOss.DatabaseManager.MySql.Tests.DatabaseComms;

namespace TcfOss.DatabaseManager.MySql.Tests.App;

public class MyDownloadSchemaTests(MyInfoSchemaContextFixture fixture)
    : IClassFixture<MyInfoSchemaContextFixture>
{
    private readonly MyInfoSchemaContextFixture _fixture = fixture;

    [Fact]
    public async Task WritesObjects()
    {
        var (_, fs) = await DownloadAsync(GetLibraryConfig());

        const string bookText = """
            CREATE TABLE `book`
            (
                `book_id` INT NOT NULL AUTO_INCREMENT,
                `title` VARCHAR(255) NOT NULL,
                `subtitle` VARCHAR(100) NULL DEFAULT NULL,
                `description` TEXT NULL DEFAULT NULL,
                `publication_year` SMALLINT NULL DEFAULT NULL,
                `publisher` VARCHAR(100) NULL DEFAULT NULL,
                `acquisition_cost` DECIMAL(10,2) NOT NULL DEFAULT 0.00,
                `acquisition_date` DATE NULL DEFAULT NULL,
                `isbn` VARCHAR(20) NULL DEFAULT NULL,
                `full_title` VARCHAR(400) GENERATED ALWAYS AS (CONCAT(CONCAT_WS(': ', `title`, `subtitle`), IF((`publication_year` IS NOT NULL), CONCAT(' (', `publication_year`, ')'), ''))) VIRTUAL,
                PRIMARY KEY (`book_id`)
            ) ENGINE InnoDB CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
            """;

        Assert.NotNull(fs.AllDirectories);
        Assert.Equal(bookText, fs.GetFile("LibraryCatalog/Tables/book.sql").TextContents.TrimEnd());
    }

    [Fact]
    public async Task FormatsAndParsesEachObjectKind()
    {
        MyConfig config = GetLibraryConfig();
        config = config with { Formatting = config.Formatting with { TabSize = 2, OpeningParensOnNewLine = false } };
        var (_, fs) = await DownloadAsync(config);
        var parser = new TextParser(new MyLexer(), new MyParser());

        string table = fs.GetFile("LibraryCatalog/Tables/book.sql").TextContents;
        Assert.Contains("CREATE TABLE `book` (", table);
        Assert.Contains("\n  `book_id`", table);
        Assert.IsType<CreateTable>(Assert.Single(parser.ParseText(table), statement => statement is not InertOnly));

        string view = fs.GetFile("LibraryActivity/Views/available_books.sql").TextContents;
        Assert.Contains("\n  DEFINER", view);
        Assert.IsType<CreateView>(Assert.Single(parser.ParseText(view), statement => statement is not InertOnly));

        (string path, Type statementType)[] programs =
        [
            ("LibraryCatalog/Triggers/tr_genre_before_update.sql", typeof(CreateTrigger)),
            ("LibraryActivity/Functions/get_late_charge.sql", typeof(CreateFunction)),
            ("LibraryActivity/Procedures/search_available_books.sql", typeof(CreateProcedure)),
            ("LibraryIdentity/Events/deactivate_stale_users.sql", typeof(CreateEvent)),
        ];
        foreach ((string path, Type statementType) in programs)
        {
            string sql = fs.GetFile(path).TextContents;
            Assert.StartsWith("DELIMITER //", sql);
            Assert.EndsWith($"//{Environment.NewLine}{Environment.NewLine}DELIMITER ;{Environment.NewLine}", sql);
            Assert.Contains("\n  DEFINER", sql);
            Assert.IsType(statementType, Assert.Single(parser.ParseText(sql),
                statement => statement is not InertOnly and not MySql.Statements.SetDelimiter));
        }
    }

    private static MyConfig GetLibraryConfig()
    {
        MyConfig config = TestConfig.GetMyTestConfig();
        (string Schema, string RootPath)[] schemas =
        [
            ("library_catalog", "LibraryCatalog"),
            ("library_identity", "LibraryIdentity"),
            ("library_activity", "LibraryActivity")
        ];

        return config with
        {
            Schemas = schemas.ToDictionary(
                schema => new SchemaIdentifier(schema.Schema, config.Catalog),
                schema => new MySchemaMapping
                {
                    SchemaName = new SchemaIdentifier(schema.Schema, config.Catalog),
                    RootPath = schema.RootPath,
                    SchemaDefaults = config.ServerDefaults
                }
            )
        };
    }

    private async Task<(FileWriter writer, MockFileSystem fs)> DownloadAsync(MyConfig config)
    {
        var fs = new MockFileSystem();
        var writer = new FileWriter(fs, new TestLogger<FileWriter>());
        var repo = new InfoSchemaRepo(config, _fixture.CreateFactory(), new FakeRawEntityRetriever());
        var parser = new TextParser(new MyLexer(), new MyParser());
        var functionNameProvider = new MyFunctionNameProvider();
        var loader = new MyDbDefinitionLoader(config, repo, parser, functionNameProvider, new TestLogger<MyDbDefinitionLoader>());
        var downloader = new MyDownloadSchema(config, new TestLogger<MyDownloadSchema>(), loader, writer, parser, functionNameProvider);

        await downloader.ExecuteAsync();
        return (writer, fs);
    }
}
