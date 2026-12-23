using System.IO.Abstractions;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.MsSql.Configuration;

namespace TcfOss.DatabaseManager.MsSql.Tests.Fixtures;

public static class MsConfigHelpers
{
    public static MsConfigLoader GetMsConfigLoader(IFileSystem? fileSystem = null, ILogger<MsConfigLoader>? logger = null)
    {
        fileSystem ??= new FileSystem();
        logger ??= new LoggerFactory().CreateLogger<MsConfigLoader>();
        return new MsConfigLoader(fileSystem, logger);
    }
}
