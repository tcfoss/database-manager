using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.MySql.Configuration;

namespace TcfOss.DatabaseManager.MySql.Tests.Fixtures;

public static class MyConfigHelpers
{
    public static MyConfigLoader GetMyConfigLoader(IFileSystem? fileSystem = null, ILogger<MyConfigLoader>? logger = null)
    {
        fileSystem ??= new MockFileSystem();
        logger ??= new LoggerFactory().CreateLogger<MyConfigLoader>();

        return new MyConfigLoader(fileSystem, logger);
    }
}
