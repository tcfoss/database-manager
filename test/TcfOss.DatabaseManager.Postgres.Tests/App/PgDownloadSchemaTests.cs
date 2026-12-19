using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DatabaseComms;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Postgres.App;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;
using TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

namespace TcfOss.DatabaseManager.Postgres.Tests.App;

public class PgDownloadSchemaTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private readonly PgContextFixture _fixture = fixture;

    [Fact]
    public async Task WritesOneFilePerTableUnderEachSchemaTablesDirectory()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        Assert.Equal(
            [Path.Combine("LibraryActivity", "Tables"), Path.Combine("LibraryCatalog", "Tables"), Path.Combine("LibraryIdentity", "Tables")],
            writer.Directories.Order(StringComparer.Ordinal));
        Assert.Contains(Path.Combine("LibraryCatalog", "Tables", "book.sql"), writer.Files.Keys);
        Assert.Contains(Path.Combine("LibraryActivity", "Tables", "branch_closure_2026.sql"), writer.Files.Keys);
        Assert.All(writer.Files.Keys, path => Assert.Equal("Tables", Path.GetFileName(Path.GetDirectoryName(path))));
        Assert.DoesNotContain(writer.Files.Keys, path => Path.GetFileNameWithoutExtension(path) == StoredMetadataConstants.TableName);
    }

    [Fact]
    public async Task FormatsTablesThroughTheFormatter()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        string book = writer.Files[Path.Combine("LibraryCatalog", "Tables", "book.sql")];
        Assert.StartsWith("CREATE TABLE \"library_catalog\".\"book\"", book, StringComparison.Ordinal);
        Assert.EndsWith(";" + Environment.NewLine, book, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmitsPostgresTableOptions()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        string partition = writer.Files[Path.Combine("LibraryActivity", "Tables", "branch_closure_2026.sql")];
        Assert.Contains("PARTITION OF", partition, StringComparison.Ordinal);
        string parent = writer.Files[Path.Combine("LibraryActivity", "Tables", "branch_closure.sql")];
        Assert.Contains("PARTITION BY", parent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OmitsDefaultStorageAndCollationWhenConfigured()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        string book = writer.Files[Path.Combine("LibraryCatalog", "Tables", "book.sql")];
        Assert.DoesNotContain("STORAGE", book, StringComparison.Ordinal);
        Assert.DoesNotContain("\"default\"", book, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmitsDefaultStorageAndCollationWhenNotOmitted()
    {
        PgConfig config = GetLibraryConfig();
        config = config with { DifferFormatting = config.DifferFormatting with { OmitModifiersIfDefault = false } };

        RecordingFileWriter writer = await DownloadAsync(config);

        string book = writer.Files[Path.Combine("LibraryCatalog", "Tables", "book.sql")];
        Assert.Contains("STORAGE PLAIN", book, StringComparison.Ordinal);
        Assert.Contains("STORAGE EXTENDED", book, StringComparison.Ordinal);
        Assert.Contains("COLLATE \"pg_catalog\".\"default\"", book, StringComparison.Ordinal);
    }

    private async Task<RecordingFileWriter> DownloadAsync(PgConfig config)
    {
        var writer = new RecordingFileWriter();
        var loader = new PgDbDefinitionLoader(
            config,
            new PgObjectRepo(_fixture.CreateFactory(), new RecordedDeparsedTextRetriever()),
            NullLogger<PgDbDefinitionLoader>.Instance);
        var download = new PgDownloadSchema(
            config,
            NullLogger<PgDownloadSchema>.Instance,
            loader,
            writer,
            new TextParser(new PgLexer(), new PgParser()),
            new PgFunctionNameProvider());

        await download.ExecuteAsync();
        return writer;
    }

    private static PgConfig GetLibraryConfig()
    {
        PgConfig config = PgTestConfig.GetTestConfig(formatSettings: new FormattingSettings { ObjectNamePrefixWithSchema = true });
        (string Schema, string RootPath)[] schemas =
        [
            ("library_catalog", "LibraryCatalog"),
            ("library_identity", "LibraryIdentity"),
            ("library_activity", "LibraryActivity")
        ];
        return config with
        {
            Schemas = schemas.ToDictionary(
                schema => new SchemaIdentifier(schema.Schema, new CatalogIdentifier(config.CatalogName)),
                schema => new PgSchemaMapping
                {
                    SchemaName = new SchemaIdentifier(schema.Schema, new CatalogIdentifier(config.CatalogName)),
                    RootPath = schema.RootPath
                })
        };
    }

    private sealed class RecordingFileWriter : IWriteFiles
    {
        public List<string> Directories { get; } = [];
        public Dictionary<string, string> Files { get; } = [];

        public void RenameExistingFile(string filePath)
        {
            throw new NotSupportedException();
        }

        public void CreateDirectory(string path)
        {
            Directories.Add(path);
        }

        public void WriteTextToFile(string filePath, string text, FileExistsAction fileExistsAction)
        {
            Assert.Contains(Path.GetDirectoryName(filePath), Directories);
            Files.Add(filePath, text);
        }

        public StreamWriter? GetFileStreamWriter(string filePath, FileExistsAction fileExistsAction)
        {
            throw new NotSupportedException();
        }

        public string? GetNextBackupExtension(string directory, string fileName)
        {
            throw new NotSupportedException();
        }
    }
}
