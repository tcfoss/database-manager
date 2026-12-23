using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Postgres.Configuration;

namespace TcfOss.DatabaseManager.Postgres.Tests.Fixtures;

public static class PgConfigHelpers
{
    public static PgConfigLoader GetPgConfigLoader(IFileSystem? fileSystem = null, ILogger<PgConfigLoader>? logger = null)
    {
        fileSystem ??= new MockFileSystem();
        logger ??= new LoggerFactory().CreateLogger<PgConfigLoader>();

        return new PgConfigLoader(fileSystem, logger);
    }
}
