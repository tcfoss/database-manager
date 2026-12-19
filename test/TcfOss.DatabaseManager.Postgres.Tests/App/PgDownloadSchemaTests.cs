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
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;
using TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

namespace TcfOss.DatabaseManager.Postgres.Tests.App;

public class PgDownloadSchemaTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private readonly PgContextFixture _fixture = fixture;

    [Fact]
    public async Task WritesEachObjectKindToItsOwnDirectory()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        Assert.Equal(
            [
                Path.Combine("LibraryActivity", "Functions"), Path.Combine("LibraryActivity", "MaterializedViews"),
                Path.Combine("LibraryActivity", "Procedures"), Path.Combine("LibraryActivity", "Tables"),
                Path.Combine("LibraryActivity", "Types"), Path.Combine("LibraryActivity", "Views"),
                Path.Combine("LibraryCatalog", "Collations"), Path.Combine("LibraryCatalog", "Domains"),
                Path.Combine("LibraryCatalog", "Functions"), Path.Combine("LibraryCatalog", "Sequences"),
                Path.Combine("LibraryCatalog", "Tables"), Path.Combine("LibraryCatalog", "Types"),
                Path.Combine("LibraryIdentity", "Functions"), Path.Combine("LibraryIdentity", "Tables")
            ],
            writer.Directories.Order(StringComparer.Ordinal));
        Assert.Contains(Path.Combine("LibraryCatalog", "Tables", "book.sql"), writer.Files.Keys);
        Assert.Contains(Path.Combine("LibraryActivity", "Tables", "branch_closure_2026.sql"), writer.Files.Keys);
        Assert.Contains(Path.Combine("LibraryActivity", "Views", "available_books.sql"), writer.Files.Keys);
        Assert.Contains(Path.Combine("LibraryActivity", "MaterializedViews", "book_rental_totals.sql"), writer.Files.Keys);
        Assert.Contains(Path.Combine("LibraryActivity", "Functions", "log_active_rental.sql"), writer.Files.Keys);
        Assert.Contains(Path.Combine("LibraryActivity", "Procedures", "refresh_book_rental_totals.sql"), writer.Files.Keys);
        Assert.Contains(Path.Combine("LibraryActivity", "Types", "closure_period.sql"), writer.Files.Keys);
        Assert.Contains(Path.Combine("LibraryCatalog", "Domains", "accession_code.sql"), writer.Files.Keys);
        Assert.Contains(Path.Combine("LibraryCatalog", "Sequences", "accession_number.sql"), writer.Files.Keys);
        Assert.Contains(Path.Combine("LibraryCatalog", "Collations", "catalog_title.sql"), writer.Files.Keys);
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
    public async Task WritesTableIndexesStateTriggersAndCommentsInTableOrder()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        string rental = writer.Files[Path.Combine("LibraryActivity", "Tables", "active_rental.sql")];
        AssertInOrder(rental,
            "CREATE TABLE \"library_activity\".\"active_rental\"",
            "CREATE INDEX \"idx_active_rental_patron_id\"",
            "OWNER TO \"admin\";",
            "TRIGGER \"tr_active_rental_after_insert\"",
            "TRIGGER \"tr_active_rental_before_delete\"",
            "COMMENT ON COLUMN \"library_activity\".\"active_rental\".\"really_active\" IS ");
        string user = writer.Files[Path.Combine("LibraryIdentity", "Tables", "site_user.sql")];
        AssertInOrder(user, "ENABLE ROW LEVEL SECURITY", "CREATE POLICY \"site_user_employee_only\"");
    }

    [Fact]
    public async Task WritesViewsAndMaterializedViewsWithOwnersAndIndexes()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        string view = writer.Files[Path.Combine("LibraryActivity", "Views", "available_books.sql")];
        AssertInOrder(view, "VIEW \"library_activity\".\"available_books\"",
            "ALTER VIEW \"library_activity\".\"available_books\" OWNER TO \"admin\";");
        string totals = writer.Files[Path.Combine("LibraryActivity", "MaterializedViews", "book_rental_totals.sql")];
        AssertInOrder(totals, "CREATE MATERIALIZED VIEW \"library_activity\".\"book_rental_totals\"",
            "ALTER MATERIALIZED VIEW \"library_activity\".\"book_rental_totals\" OWNER TO \"admin\";",
            "CREATE UNIQUE INDEX \"idx_book_rental_totals_book_id\"");
    }

    [Fact]
    public async Task WritesRoutinesWithOwners()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        string function = writer.Files[Path.Combine("LibraryActivity", "Functions", "get_late_charge.sql")];
        AssertInOrder(function, "FUNCTION \"library_activity\".\"get_late_charge\"",
            "ALTER FUNCTION \"library_activity\".\"get_late_charge\"(INT, NUMERIC)", "OWNER TO \"librarian\";");
        string procedure = writer.Files[Path.Combine("LibraryActivity", "Procedures", "refresh_book_rental_totals.sql")];
        AssertInOrder(procedure, "PROCEDURE \"library_activity\".\"refresh_book_rental_totals\"",
            "ALTER PROCEDURE \"library_activity\".\"refresh_book_rental_totals\"()", "OWNER TO \"admin\";");
    }

    [Fact]
    public async Task WritesOverloadsToOneFileInSignatureOrder()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig(), definition =>
        {
            PgStoredFunction function = definition.Functions.Values.Single(item => item.Name.Name == "get_late_charge");
            PgStoredFunction overload = function with { Parameters = [function.Parameters[0]] };
            definition.Functions.Add(overload.Identity, overload);
            return definition;
        });

        string functions = writer.Files[Path.Combine("LibraryActivity", "Functions", "get_late_charge.sql")];
        AssertInOrder(functions, "ALTER FUNCTION \"library_activity\".\"get_late_charge\"(INT)",
            "ALTER FUNCTION \"library_activity\".\"get_late_charge\"(INT, NUMERIC)");
    }

    [Fact]
    public async Task WritesTypesDomainsSequencesAndCollationsWithOwnersAndComments()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        AssertInOrder(writer.Files[Path.Combine("LibraryCatalog", "Types", "book_format.sql")],
            "CREATE TYPE \"library_catalog\".\"book_format\" AS ENUM",
            "ALTER TYPE \"library_catalog\".\"book_format\" OWNER TO \"admin\";",
            "COMMENT ON TYPE \"library_catalog\".\"book_format\" IS ");
        AssertInOrder(writer.Files[Path.Combine("LibraryCatalog", "Domains", "accession_code.sql")],
            "CREATE DOMAIN \"library_catalog\".\"accession_code\"",
            "ALTER DOMAIN \"library_catalog\".\"accession_code\" OWNER TO \"librarian\";");
        AssertInOrder(writer.Files[Path.Combine("LibraryCatalog", "Sequences", "accession_number.sql")],
            "CREATE SEQUENCE \"library_catalog\".\"accession_number\"",
            "ALTER SEQUENCE \"library_catalog\".\"accession_number\" OWNER TO \"librarian\";");
        AssertInOrder(writer.Files[Path.Combine("LibraryCatalog", "Collations", "catalog_title.sql")],
            "CREATE COLLATION \"library_catalog\".\"catalog_title\"",
            "ALTER COLLATION \"library_catalog\".\"catalog_title\" OWNER TO \"admin\";");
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
    public async Task OmitsDefaultModifiersAndStorageWhenConfigured()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        string book = writer.Files[Path.Combine("LibraryCatalog", "Tables", "book.sql")];
        Assert.DoesNotContain("STORAGE", book, StringComparison.Ordinal);
        Assert.DoesNotContain("\"default\"", book, StringComparison.Ordinal);
        Assert.All(writer.Files.Values, text =>
        {
            Assert.DoesNotContain("TABLESPACE", text, StringComparison.Ordinal);
            Assert.DoesNotContain("USING \"heap\"", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task EmitsDefaultModifiersAndStorageWhenNotOmitted()
    {
        PgConfig config = GetLibraryConfig();
        config = config with { DifferFormatting = config.DifferFormatting with { OmitModifiersIfDefault = false } };

        RecordingFileWriter writer = await DownloadAsync(config);

        string book = writer.Files[Path.Combine("LibraryCatalog", "Tables", "book.sql")];
        Assert.Contains("STORAGE PLAIN", book, StringComparison.Ordinal);
        Assert.Contains("STORAGE EXTENDED", book, StringComparison.Ordinal);
        Assert.Contains("COLLATE \"pg_catalog\".\"default\"", book, StringComparison.Ordinal);
        Assert.Contains("USING \"heap\" TABLESPACE \"pg_default\"", book, StringComparison.Ordinal);
        string totals = writer.Files[Path.Combine("LibraryActivity", "MaterializedViews", "book_rental_totals.sql")];
        Assert.Contains("USING \"heap\"", totals, StringComparison.Ordinal);
        Assert.Contains("(\"book_id\") TABLESPACE \"pg_default\"", totals, StringComparison.Ordinal);
        string partitioned = writer.Files[Path.Combine("LibraryActivity", "Tables", "branch_closure.sql")];
        Assert.DoesNotContain("TABLESPACE", partitioned, StringComparison.Ordinal);
    }

    private static void AssertInOrder(string text, params string[] fragments)
    {
        int position = 0;
        foreach (string fragment in fragments)
        {
            int index = text.IndexOf(fragment, position, StringComparison.Ordinal);
            Assert.True(index >= 0, $"Expected '{fragment}' after position {position} in:{Environment.NewLine}{text}");
            position = index + fragment.Length;
        }
    }

    private async Task<RecordingFileWriter> DownloadAsync(PgConfig config, Func<PgDefinition, PgDefinition>? transform = null)
    {
        var writer = new RecordingFileWriter();
        var loader = new PgDbDefinitionLoader(
            config,
            new PgObjectRepo(_fixture.CreateFactory(), new RecordedDeparsedTextRetriever()),
            NullLogger<PgDbDefinitionLoader>.Instance);
        var download = new PgDownloadSchema(
            config,
            NullLogger<PgDownloadSchema>.Instance,
            new TransformingLoader(loader, transform ?? (definition => definition)),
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

    private sealed class TransformingLoader(ILoadDbDefinition<PgDefinition> inner, Func<PgDefinition, PgDefinition> transform)
        : ILoadDbDefinition<PgDefinition>
    {
        private readonly ILoadDbDefinition<PgDefinition> _inner = inner;
        private readonly Func<PgDefinition, PgDefinition> _transform = transform;

        public async Task<PgDefinition> LoadDefinitionAsync(CancellationToken cancellationToken = default)
        {
            return _transform(await _inner.LoadDefinitionAsync(cancellationToken));
        }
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
