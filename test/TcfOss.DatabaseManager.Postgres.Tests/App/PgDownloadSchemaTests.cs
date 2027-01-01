using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DatabaseComms;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Expressions.Components;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Tests;
using TcfOss.DatabaseManager.Postgres.App;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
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
        var (writer, fs) = await DownloadAsync(GetLibraryConfig());

        Assert.Equal(
            [
                Path.Combine("LibraryActivity", "Functions"),
                Path.Combine("LibraryActivity", "MaterializedViews"),
                Path.Combine("LibraryActivity", "Procedures"),
                Path.Combine("LibraryActivity", "Tables"),
                Path.Combine("LibraryActivity", "Types"),
                Path.Combine("LibraryActivity", "Views"),
                Path.Combine("LibraryCatalog", "Collations"),
                Path.Combine("LibraryCatalog", "Domains"),
                Path.Combine("LibraryCatalog", "Functions"),
                Path.Combine("LibraryCatalog", "Sequences"),
                Path.Combine("LibraryCatalog", "Tables"),
                Path.Combine("LibraryCatalog", "Types"),
                Path.Combine("LibraryIdentity", "Functions"),
                Path.Combine("LibraryIdentity", "Tables")
            ],
            fs.AllDirectories.Where(d => d.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Length >= 2).Select(d => d.TrimStart(Path.DirectorySeparatorChar)).Order(StringComparer.Ordinal));
        GetExpectations(fs).AssertFileSet(fs.AllFiles.Select(f => f.TrimStart(Path.DirectorySeparatorChar)));
        Assert.DoesNotContain(fs.AllFiles, path => Path.GetFileNameWithoutExtension(path) == StoredMetadataConstants.TableName);
    }

    [Fact]
    public async Task WritesTableWithGeneratedColumnAndTriggers()
    {
        var (writer, fs) = await DownloadAsync(GetLibraryConfig());

        GetExpectations(fs).AssertTableWithGeneratedColumnAndTriggers();
    }

    [Fact]
    public async Task WritesTableWithConstraintsIndexesTriggersAndComments()
    {
        var (writer, fs) = await DownloadAsync(GetLibraryConfig());

        GetExpectations(fs).AssertTableWithConstraintsIndexesTriggersAndComments();
    }

    [Fact]
    public async Task WritesTableWithRowLevelSecurityAndPolicies()
    {
        var (writer, fs) = await DownloadAsync(GetLibraryConfig());

        GetExpectations(fs).AssertTableWithRowLevelSecurityAndPolicies();
    }

    [Fact]
    public async Task WritesPartitionedTableAndPartition()
    {
        var (writer, fs) = await DownloadAsync(GetLibraryConfig());

        GetExpectations(fs).AssertPartitionedTableAndPartition();
    }

    [Fact]
    public async Task WritesView()
    {
        var (writer, fs) = await DownloadAsync(GetLibraryConfig());

        GetExpectations(fs).AssertView();
    }

    [Fact]
    public async Task WritesMaterializedViewWithIndex()
    {
        var (writer, fs) = await DownloadAsync(GetLibraryConfig());

        GetExpectations(fs).AssertMaterializedViewWithIndex();
    }

    [Fact]
    public async Task WritesRoutinesWithOwners()
    {
        var (writer, fs) = await DownloadAsync(GetLibraryConfig());

        GetExpectations(fs).AssertRoutinesWithOwners();
    }

    [Fact]
    public async Task WritesTypesWithOwnersAndComments()
    {
        var (writer, fs) = await DownloadAsync(GetLibraryConfig());

        GetExpectations(fs).AssertTypesWithOwnersAndComments();
    }

    [Fact]
    public async Task WritesDomainSequenceAndCollationWithOwners()
    {
        var (writer, fs) = await DownloadAsync(GetLibraryConfig());

        GetExpectations(fs).AssertDomainSequenceAndCollationWithOwners();
    }

    [Fact]
    public async Task WritesOverloadsToOneFileInSignatureOrder()
    {
        var (writer, fs) = await DownloadAsync(GetLibraryConfig(), definition =>
        {
            PgStoredFunction function = definition.Functions.Values.Single(item => item.Name.Name == "get_late_charge");
            PgStoredFunction overload = function with { Parameters = [function.Parameters[0]] };
            definition.Functions.Add(overload.Identity, overload);
            return definition;
        });

        string functions = fs.GetFile("LibraryActivity/Functions/get_late_charge.sql").TextContents;
        PgLibraryDownloadExpectations.AssertInOrder(functions, "ALTER FUNCTION \"library_activity\".\"get_late_charge\"(INT)",
            "ALTER FUNCTION \"library_activity\".\"get_late_charge\"(INT, NUMERIC)");
    }

    [Fact]
    public async Task OmitsDefaultModifiersAndStorageWhenConfigured()
    {
        var (writer, fs) = await DownloadAsync(GetLibraryConfig());

        string book = fs.GetFile("LibraryCatalog/Tables/book.sql").TextContents;
        Assert.DoesNotContain("STORAGE", book, StringComparison.Ordinal);
        Assert.DoesNotContain("\"default\"", book, StringComparison.Ordinal);
        Assert.All(fs.AllFiles.Select(path => fs.GetFile(path).TextContents), text =>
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

        var (writer, fs) = await DownloadAsync(config);

        string book = fs.GetFile("LibraryCatalog/Tables/book.sql").TextContents;
        Assert.Contains("STORAGE PLAIN", book, StringComparison.Ordinal);
        Assert.Contains("STORAGE EXTENDED", book, StringComparison.Ordinal);
        Assert.Contains("COLLATE \"pg_catalog\".\"default\"", book, StringComparison.Ordinal);
        Assert.Contains("USING \"heap\" TABLESPACE \"pg_default\"", book, StringComparison.Ordinal);
        string totals = fs.GetFile("LibraryActivity/MaterializedViews/book_rental_totals.sql").TextContents;
        Assert.Contains("USING \"heap\"", totals, StringComparison.Ordinal);
        Assert.Contains("(\"book_id\") TABLESPACE \"pg_default\"", totals, StringComparison.Ordinal);
        string partitioned = fs.GetFile("LibraryActivity/Tables/branch_closure.sql").TextContents;
        Assert.DoesNotContain("TABLESPACE", partitioned, StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeepsExplicitStorageOnPartitionedTable()
    {
        var (writer, fs) = await DownloadAsync(GetLibraryConfig(), definition =>
        {
            ObjectHandle handle = definition.Tables.Keys.Single(key => key.Name == "branch_closure");
            definition.Tables[handle] = definition.Tables[handle] with { Tablespace = new Identifier("archive_space") };
            return definition;
        });

        string partitioned = fs.GetFile("LibraryActivity/Tables/branch_closure.sql").TextContents;
        Assert.Contains("TABLESPACE \"archive_space\"", partitioned, StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeepsStorageOnPartitionWhoseParentIsNotAvailable()
    {
        var (writer, fs) = await DownloadAsync(GetLibraryConfig(), definition =>
        {
            definition.Tables.Remove(definition.Tables.Keys.Single(key => key.Name == "branch_closure"));
            return definition;
        });

        Assert.DoesNotContain("LibraryActivity/Tables/branch_closure.sql", fs.AllFiles);
        string partition = fs.GetFile("LibraryActivity/Tables/branch_closure_2026.sql").TextContents;
        Assert.Contains("USING \"heap\"", partition, StringComparison.Ordinal);
        Assert.Contains("TABLESPACE \"pg_default\"", partition, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OmitsOwnerStatementForUnownedSequence()
    {
        var (writer, fs) = await DownloadAsync(GetLibraryConfig(), definition =>
        {
            ObjectHandle handle = definition.Sequences.Keys.Single(key => key.Name == "accession_number");
            definition.Sequences[handle] = definition.Sequences[handle] with { Owner = null };
            return definition;
        });

        string sequence = fs.GetFile("LibraryCatalog/Sequences/accession_number.sql").TextContents;
        Assert.DoesNotContain("OWNER TO", sequence, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "book_no_overlap")]
    [InlineData("book_no_overlap_idx", "book_no_overlap_idx")]
    public async Task WritesExclusionBackingIndexComment(string? backingIndexName, string commentedIndex)
    {
        PgConfig config = GetLibraryConfig();
        var (writer, fs) = await DownloadAsync(config, definition =>
        {
            PgTable book = definition.Tables.Values.Single(table => table.Name.Name == "book");
            var exclusion = new PgTableConstraint.Exclusion(
                [new PgTableConstraint.Exclusion.Element(new PgKeyPart.Column(book.Columns[0].Name), new PgOperatorReference("="))],
                new Identifier("book_no_overlap"))
            {
                BackingIndex = new PgBackingIndex(backingIndexName == null ? null : new Identifier(backingIndexName))
            };
            book.Exclusions.Add(exclusion.Name, exclusion);
            definition.Comments.Add(new PgCommentTarget.DatabaseObject(PgCommentObjectType.Index,
                ObjectIdentifier.FromStrings(config.CatalogName, "library_catalog", commentedIndex, config.QuoteStyle)), "No overlaps");
            return definition;
        });

        string book = fs.GetFile("LibraryCatalog/Tables/book.sql").TextContents;
        PgLibraryDownloadExpectations.AssertInOrder(book,
        "EXCLUDE",
            $"COMMENT ON INDEX \"library_catalog\".\"{commentedIndex}\" IS 'No overlaps'");
    }

    [Fact]
    public async Task ReportsCommentsWhoseObjectIsNotDownloaded()
    {
        PgConfig config = GetLibraryConfig();
        var logger = new TestLogger<PgDownloadSchema>();

        var (writer, fs) = await DownloadAsync(config, definition =>
        {
            definition.Comments.Add(new PgCommentTarget.DatabaseObject(PgCommentObjectType.Table,
                ObjectIdentifier.FromStrings(config.CatalogName, "library_catalog", "missing_table", config.QuoteStyle)), "Gone");
            return definition;
        }, logger);

        Assert.DoesNotContain(fs.AllFiles.Select(path => fs.GetFile(path).TextContents), text => text.Contains("Gone", StringComparison.Ordinal));
        TestLogger.LogEntry warning = Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.Contains("missing_table", warning.Message, StringComparison.Ordinal);
    }

    private static PgLibraryDownloadExpectations GetExpectations(MockFileSystem fs)
    {
        return new PgLibraryDownloadExpectations(path => fs.GetFile(path).TextContents, PgLibraryDownloadVariant.ForMajorVersion(18));
    }

    private async Task<(FileWriter writer, MockFileSystem fs)> DownloadAsync(PgConfig config, Func<PgDefinition, PgDefinition>? transform = null,
        ILogger<PgDownloadSchema>? logger = null)
    {
        var fs = new MockFileSystem();
        var writer = new FileWriter(fs, new TestLogger<FileWriter>());
        var loader = new PgDbDefinitionLoader(
            config,
            new PgObjectRepo(_fixture.CreateFactory(), new RecordedDeparsedTextRetriever()),
            NullLogger<PgDbDefinitionLoader>.Instance);
        var download = new PgDownloadSchema(
            config,
            logger ?? NullLogger<PgDownloadSchema>.Instance,
            new TransformingLoader(loader, transform ?? (definition => definition)),
            writer,
            new TextParser(new PgLexer(), new PgParser()),
            new PgFunctionNameProvider());

        await download.ExecuteAsync();
        return (writer, fs);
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
}
