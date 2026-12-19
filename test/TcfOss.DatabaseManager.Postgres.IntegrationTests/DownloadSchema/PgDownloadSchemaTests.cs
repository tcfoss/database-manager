using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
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

    private const string LogDirectory = "Logs";
}
