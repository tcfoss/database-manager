using System.IO.Abstractions;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Lexing;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.MsSql.Configuration;

namespace TcfOss.DatabaseManager.MsSql.App;

public class MsCommandRunner(
    MsConfig config,
    ILexer lexer,
    IParser parser,
    IFormatSqlFiles sqlFormatter,
    IWriteFiles fileWriter,
    IFileSystem fileSystem
) : CommandRunner<MsConfig>(config, lexer, parser, fileWriter, sqlFormatter, fileSystem)
{
    // void ParseFiles: base implementation will do.

    public override void ParseDefinition(string outputPath, bool relaxed = false, bool includeMeta = false, bool includeRawText = false, bool includeSourceRef = false, FileExistsAction fileExistsAction = FileExistsAction.Error)
    {
        throw new CommandException.NotImplementedForDialect("parse-definition", SqlDialect.MsSql);
    }

    public override Task DownloadSchemaAsync()
    {
        throw new CommandException.NotImplementedForDialect("download-schema", SqlDialect.MsSql);
    }

    public override Task ComputeChangesAsync(string? outputPath, FileExistsAction fileExistsAction = FileExistsAction.Error)
    {
        throw new CommandException.NotImplementedForDialect("compute-changes", SqlDialect.MsSql);
    }

    // void FormatSql: base implementation will do.
}
