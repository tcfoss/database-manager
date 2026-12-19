using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;
using TcfOss.DatabaseManager.Postgres.Tests.App;

namespace TcfOss.DatabaseManager.Postgres.IntegrationTests.DownloadSchema;

public abstract class PgDownloadSchemaTests<TBuilderEntity, TContainerEntity, TFixture> : IClassFixture<TFixture>
    where TFixture : PgDownloadSchemaFixture<TBuilderEntity, TContainerEntity>
    where TBuilderEntity : IContainerBuilder<TBuilderEntity, TContainerEntity, IContainerConfiguration>, new()
    where TContainerEntity : IContainer, IDatabaseContainer
{
    protected PgDownloadSchemaFixture<TBuilderEntity, TContainerEntity> Fixture { get; init; } = null!;

    protected abstract int MajorVersion { get; }

    private PgLibraryDownloadExpectations Expectations
    {
        get
        {
            return new PgLibraryDownloadExpectations(
                path => File.ReadAllText(Path.Combine(Fixture.RootDirectory.FullName, path)),
                PgLibraryDownloadVariant.ForMajorVersion(MajorVersion));
        }
    }

    [Fact]
    public void WritesExpectedFilesWithoutEmptyDirectories()
    {
        string root = Fixture.RootDirectory.FullName;
        List<string> entries = [.. Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path))
            .Where(path => path != LogDirectory && !path.StartsWith(LogDirectory + Path.DirectorySeparatorChar, StringComparison.Ordinal))];

        Expectations.AssertFileSet(entries.Where(path => File.Exists(Path.Combine(root, path))));
        Assert.All(entries.Where(path => Directory.Exists(Path.Combine(root, path))),
            directory => Assert.NotEmpty(Directory.EnumerateFileSystemEntries(Path.Combine(root, directory))));
    }

    [Fact]
    public void WritesTableWithGeneratedColumnAndTriggers()
    {
        Expectations.AssertTableWithGeneratedColumnAndTriggers();
    }

    [Fact]
    public void WritesTableWithConstraintsIndexesTriggersAndComments()
    {
        Expectations.AssertTableWithConstraintsIndexesTriggersAndComments();
    }

    [Fact]
    public void WritesTableWithRowLevelSecurityAndPolicies()
    {
        Expectations.AssertTableWithRowLevelSecurityAndPolicies();
    }

    [Fact]
    public void WritesPartitionedTableAndPartition()
    {
        Expectations.AssertPartitionedTableAndPartition();
    }

    [Fact]
    public void WritesView()
    {
        Expectations.AssertView();
    }

    [Fact]
    public void WritesMaterializedViewWithIndex()
    {
        Expectations.AssertMaterializedViewWithIndex();
    }

    [Fact]
    public void WritesRoutinesWithOwners()
    {
        Expectations.AssertRoutinesWithOwners();
    }

    [Fact]
    public void WritesTypesWithOwnersAndComments()
    {
        Expectations.AssertTypesWithOwnersAndComments();
    }

    [Fact]
    public void WritesDomainSequenceAndCollationWithOwners()
    {
        Expectations.AssertDomainSequenceAndCollationWithOwners();
    }

    [Fact]
    public async Task RoundTripsDownloadedObjectInventory()
    {
        var sourceManager = new SourceManager();
        var builder = new PgDefinitionBuilder(
            Fixture.PgConfig,
            sourceManager,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<PgDefinitionBuilder>.Instance);
        var parser = new TextParser(new PgLexer(), new PgParser());
        int sourceId = 0;

        foreach (var mapping in Fixture.PgConfig.Schemas.Values.OrderBy(mapping => mapping.RootPath, StringComparer.Ordinal))
        {
            foreach (string file in Directory.EnumerateFiles(mapping.RootPath, "*.sql", SearchOption.AllDirectories)
                         .Order(StringComparer.Ordinal))
            {
                Statement[] statements = [.. parser.ParseText(File.ReadAllText(file), file, sourceId)];
                builder.ProcessStatements(statements, mapping.SchemaName, sourceId);
                sourceId++;
            }
        }

        PgDefinition rebuilt = builder.ToDefinition();
        PgDefinition loaded = await Fixture.LoadCatalogDefinitionAsync(
            TestContext.Current.CancellationToken);

        AssertSameKeys("tables", loaded.Tables.Keys, rebuilt.Tables.Keys);
        AssertSameKeys("views", loaded.Views.Keys, rebuilt.Views.Keys);
        AssertSameKeys("materialized views", loaded.MaterializedViews.Keys, rebuilt.MaterializedViews.Keys);
        AssertSameKeys("sequences", loaded.Sequences.Keys, rebuilt.Sequences.Keys);
        AssertSameKeys("types", loaded.CustomTypes.Keys, rebuilt.CustomTypes.Keys);
        AssertSameKeys("collations", loaded.Collations.Keys, rebuilt.Collations.Keys);
        AssertSameKeys("functions", loaded.Functions.Keys, rebuilt.Functions.Keys);
        AssertSameKeys("procedures", loaded.Procedures.Keys, rebuilt.Procedures.Keys);
        AssertSameKeys("triggered relations", loaded.Triggers.Keys, rebuilt.Triggers.Keys);
        foreach (var (relation, triggers) in loaded.Triggers)
        {
            AssertSameKeys($"triggers on {relation}", triggers.Keys, rebuilt.Triggers[relation].Keys);
        }
    }

    private static void AssertSameKeys<T>(string kind, IEnumerable<T> expected, IEnumerable<T> actual)
        where T : notnull
    {
        T[] expectedSorted = [.. expected.OrderBy(handle => handle.ToString(), StringComparer.Ordinal)];
        T[] actualSorted = [.. actual.OrderBy(handle => handle.ToString(), StringComparer.Ordinal)];
        Assert.True(
            expectedSorted.SequenceEqual(actualSorted),
            $"Unexpected {kind} identities. Expected [{string.Join(", ", expectedSorted)}], actual [{string.Join(", ", actualSorted)}].");
    }

    private const string LogDirectory = "Logs";
}
