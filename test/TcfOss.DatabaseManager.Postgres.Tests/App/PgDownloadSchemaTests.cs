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
        GetExpectations(writer).AssertFileSet(writer.Files.Keys);
        Assert.DoesNotContain(writer.Files.Keys, path => Path.GetFileNameWithoutExtension(path) == StoredMetadataConstants.TableName);
    }

    [Fact]
    public async Task WritesTableWithGeneratedColumnAndTriggers()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        GetExpectations(writer).AssertTableWithGeneratedColumnAndTriggers();
    }

    [Fact]
    public async Task WritesTableWithConstraintsIndexesTriggersAndComments()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        GetExpectations(writer).AssertTableWithConstraintsIndexesTriggersAndComments();
    }

    [Fact]
    public async Task WritesTableWithRowLevelSecurityAndPolicies()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        GetExpectations(writer).AssertTableWithRowLevelSecurityAndPolicies();
    }

    [Fact]
    public async Task WritesPartitionedTableAndPartition()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        GetExpectations(writer).AssertPartitionedTableAndPartition();
    }

    [Fact]
    public async Task WritesView()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        GetExpectations(writer).AssertView();
    }

    [Fact]
    public async Task WritesMaterializedViewWithIndex()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        GetExpectations(writer).AssertMaterializedViewWithIndex();
    }

    [Fact]
    public async Task WritesRoutinesWithOwners()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        GetExpectations(writer).AssertRoutinesWithOwners();
    }

    [Fact]
    public async Task WritesTypesWithOwnersAndComments()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        GetExpectations(writer).AssertTypesWithOwnersAndComments();
    }

    [Fact]
    public async Task WritesDomainSequenceAndCollationWithOwners()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig());

        GetExpectations(writer).AssertDomainSequenceAndCollationWithOwners();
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
        PgLibraryDownloadExpectations.AssertInOrder(functions, "ALTER FUNCTION \"library_activity\".\"get_late_charge\"(INT)",
            "ALTER FUNCTION \"library_activity\".\"get_late_charge\"(INT, NUMERIC)");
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

    [Fact]
    public async Task KeepsExplicitStorageOnPartitionedTable()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig(), definition =>
        {
            ObjectHandle handle = definition.Tables.Keys.Single(key => key.Name == "branch_closure");
            definition.Tables[handle] = definition.Tables[handle] with { Tablespace = new Identifier("archive_space") };
            return definition;
        });

        string partitioned = writer.Files[Path.Combine("LibraryActivity", "Tables", "branch_closure.sql")];
        Assert.Contains("TABLESPACE \"archive_space\"", partitioned, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OmitsDefaultStorageOnPartitionWhoseParentIsNotDownloaded()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig(), definition =>
        {
            definition.Tables.Remove(definition.Tables.Keys.Single(key => key.Name == "branch_closure"));
            return definition;
        });

        Assert.DoesNotContain(Path.Combine("LibraryActivity", "Tables", "branch_closure.sql"), writer.Files.Keys);
        string partition = writer.Files[Path.Combine("LibraryActivity", "Tables", "branch_closure_2026.sql")];
        Assert.DoesNotContain("TABLESPACE", partition, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OmitsOwnerStatementForUnownedSequence()
    {
        RecordingFileWriter writer = await DownloadAsync(GetLibraryConfig(), definition =>
        {
            ObjectHandle handle = definition.Sequences.Keys.Single(key => key.Name == "accession_number");
            definition.Sequences[handle] = definition.Sequences[handle] with { Owner = null };
            return definition;
        });

        string sequence = writer.Files[Path.Combine("LibraryCatalog", "Sequences", "accession_number.sql")];
        Assert.DoesNotContain("OWNER TO", sequence, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "book_no_overlap")]
    [InlineData("book_no_overlap_idx", "book_no_overlap_idx")]
    public async Task WritesExclusionBackingIndexComment(string? backingIndexName, string commentedIndex)
    {
        PgConfig config = GetLibraryConfig();
        RecordingFileWriter writer = await DownloadAsync(config, definition =>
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

        string book = writer.Files[Path.Combine("LibraryCatalog", "Tables", "book.sql")];
        PgLibraryDownloadExpectations.AssertInOrder(book, "EXCLUDE",
            $"COMMENT ON INDEX \"library_catalog\".\"{commentedIndex}\" IS 'No overlaps'");
    }

    [Fact]
    public async Task ReportsCommentsWhoseObjectIsNotDownloaded()
    {
        PgConfig config = GetLibraryConfig();
        var logger = new TestLogger<PgDownloadSchema>();

        RecordingFileWriter writer = await DownloadAsync(config, definition =>
        {
            definition.Comments.Add(new PgCommentTarget.DatabaseObject(PgCommentObjectType.Table,
                ObjectIdentifier.FromStrings(config.CatalogName, "library_catalog", "missing_table", config.QuoteStyle)), "Gone");
            return definition;
        }, logger);

        Assert.DoesNotContain(writer.Files.Values, text => text.Contains("Gone", StringComparison.Ordinal));
        TestLogger.LogEntry warning = Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.Contains("missing_table", warning.Message, StringComparison.Ordinal);
    }

    private static PgLibraryDownloadExpectations GetExpectations(RecordingFileWriter writer)
    {
        return new PgLibraryDownloadExpectations(path => writer.Files[path], PgLibraryDownloadVariant.ForMajorVersion(18));
    }

    private async Task<RecordingFileWriter> DownloadAsync(PgConfig config, Func<PgDefinition, PgDefinition>? transform = null,
        ILogger<PgDownloadSchema>? logger = null)
    {
        var writer = new RecordingFileWriter();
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
