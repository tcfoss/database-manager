using System.IO.Abstractions.TestingHelpers;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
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
        // TODO: Clean up downloader to improve formatting.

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
            )
             ENGINE InnoDB CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci
            ;
            """;

        Assert.NotNull(fs.AllDirectories);
        Assert.Equal(bookText, fs.GetFile("LibraryCatalog/Tables/book.sql").TextContents.TrimEnd());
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
        var loader = new MyDbDefinitionLoader(config, repo, new TextParser(new MyLexer(), new MyParser()), new MyFunctionNameProvider(), new TestLogger<MyDbDefinitionLoader>());
        var downloader = new MyDownloadSchema(config, new TestLogger<MyDownloadSchema>(), loader, writer);

        await downloader.ExecuteAsync();
        return (writer, fs);
    }
}
