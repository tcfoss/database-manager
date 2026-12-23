using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.MariaDb.Configuration;

namespace TcfOss.DatabaseManager.MariaDb.Tests.Fixtures;

public static class MaConfigHelpers
{
    public static MaConfigLoader GetMaConfigLoader(IFileSystem? fileSystem = null, ILogger<MaConfigLoader>? logger = null)
    {
        fileSystem ??= new MockFileSystem();
        logger ??= new LoggerFactory().CreateLogger<MaConfigLoader>();
        return new MaConfigLoader(fileSystem, logger);
    }
}
