using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Core.Tests.Configuration;
using TcfOss.DatabaseManager.Core.Tests.Fixtures;

namespace TcfOss.DatabaseManager.Core.Tests.DefinitionBuilding;

public class DefinitionBuildingTests
{
    [Fact]
    public void Test_File_Loader()
    {
        // Arrange
        var loggerFactory = new LoggerFactory();
        var fs = new MockFileSystem();
        fs.Initialize(TestDataFileSystem.GetData());
        var config = new GenericConfigLoader(fs, loggerFactory.CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.MyTestRawConfig, []);
        var logger = loggerFactory.CreateLogger<DefinitionFileLoader<SchemaMappingBase>>();
        var fileLoader = new DefinitionFileLoader<SchemaMappingBase>(config, fs, logger);

        // Act
        var files = fileLoader.GetFiles().ToList();

        // Assert
        Assert.NotNull(files);
        Assert.NotEmpty(files);
        Assert.Equal(2, files.Count);

        var (schema1, schema1Files) = (files[0].SchemaId, files[0].Files.ToList());
        Assert.Equal("schema1", schema1.Name);
        Assert.Equal(3, schema1Files.Count);
        Assert.DoesNotContain(schema1Files, f => f.FullPath.Contains("badfile.sql"));
        Assert.Contains(schema1Files, f => f.FullPath.EndsWith("file1.sql"));
        Assert.Contains(schema1Files, f => f.FullPath.EndsWith("file2.sql"));
        Assert.Contains(schema1Files, f => f.FullPath.EndsWith("file3.sql"));
        Assert.Contains(schema1Files, f => f.RelativePath == "file1.sql");
        Assert.Contains(schema1Files, f => f.RelativePath == Path.Combine("subdir", "file3.sql"));

        var (schema2, schema2Files) = (files[1].SchemaId, files[1].Files.ToList());
        Assert.Equal("schema2", schema2.Name);
        Assert.Equal(2, schema2Files.Count);
        Assert.Contains(schema2Files, f => f.FullPath.EndsWith(Path.Combine("subdir", "file4.sql")));
        Assert.Contains(schema2Files, f => f.FullPath.EndsWith("file5.sql"));
        Assert.Contains(schema2Files, f => f.RelativePath == Path.Combine("subdir", "file4.sql"));
        Assert.Contains(schema2Files, f => f.RelativePath == "file5.sql");
    }

    [Theory]
    [InlineData(false, null, "DefaultTarget")]
    [InlineData(true, null, "DefaultTarget")]
    [InlineData(false, "TargetOverride", "TargetOverride")]
    [InlineData(true, "TargetOverride", "targetoverride")]
    public void DuplicateGuard_ReportsSelectedTargetAndPreservesSource(bool normalize, string? targetOverride, string expectedTarget)
    {
        Func<Identifier, Identifier>? transform = normalize
            ? identifier => identifier with { Name = identifier.Name.ToLowerInvariant() }
            : null;
        var guard = new BuilderDuplicateGuard("column", new Identifier("DefaultTarget"), transform);
        var source = new SourceRef(42, 10, 20);
        guard.AddGuarded("DEFAULT", source);

        var error = Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(() =>
            guard.AddGuarded("DEFAULT", source, targetOverride == null ? null : new Identifier(targetOverride)));

        Assert.Contains("'DEFAULT'", error.Message, StringComparison.Ordinal);
        Assert.Contains($"on column {expectedTarget}.", error.Message, StringComparison.Ordinal);
        Assert.Equal(source, error.ObjectSourceRef);
    }
}
