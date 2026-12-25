using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.MsSql.App;
using TcfOss.DatabaseManager.MsSql.BuiltIn;
using TcfOss.DatabaseManager.MsSql.Configuration;
using TcfOss.DatabaseManager.MsSql.Lexing;
using TcfOss.DatabaseManager.MsSql.Parsing;

namespace TcfOss.DatabaseManager.MsSql.Tests.App;

public class MsCommandRunnerTests
{
    [Fact]
    public void ParseDefinition_ReportsUnsupportedCommand()
    {
        var exception = Assert.Throws<CommandException.NotImplementedForDialect>(() =>
            CreateRunner().ParseDefinition("/definition.json"));

        Assert.Contains("parse-definition", exception.Message);
        Assert.Contains("SQL Server", exception.Message);
    }

    [Fact]
    public async Task DownloadSchema_ReportsUnsupportedCommand()
    {
        var exception = await Assert.ThrowsAsync<CommandException.NotImplementedForDialect>(async () =>
            await CreateRunner().DownloadSchemaAsync());

        Assert.Contains("download-schema", exception.Message);
        Assert.Contains("SQL Server", exception.Message);
    }

    [Fact]
    public async Task ComputeChanges_ReportsUnsupportedCommand()
    {
        var exception = await Assert.ThrowsAsync<CommandException.NotImplementedForDialect>(async () =>
            await CreateRunner().ComputeChangesAsync("/changes.sql"));

        Assert.Contains("compute-changes", exception.Message);
        Assert.Contains("SQL Server", exception.Message);
    }

    private static MsCommandRunner CreateRunner()
    {
        var config = TestConfig.GetMsTestConfig();
        var lexer = new MsLexer();
        var parser = new MsParser();
        var fileSystem = new MockFileSystem();
        var writer = new FileWriter(fileSystem, NullLogger<FileWriter>.Instance);
        var formatter = new SqlFormatter<MsConfig>(config, writer, new TextParser(lexer, parser),
            new MsFunctionNameProvider(), fileSystem, NullLogger<SqlFormatter<MsConfig>>.Instance);
        return new MsCommandRunner(config, lexer, parser, formatter, writer, fileSystem);
    }
}
