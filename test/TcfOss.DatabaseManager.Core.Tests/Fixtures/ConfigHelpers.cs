using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.Configuration;

namespace TcfOss.DatabaseManager.Core.Tests.Fixtures;

public class ConfigHelpers
{
    public static GenericConfigLoader GetGenericConfigLoader(IFileSystem? fileSystem = null, ILogger<GenericConfigLoader>? logger = null)
    {
        fileSystem ??= new MockFileSystem();
        logger ??= new LoggerFactory().CreateLogger<GenericConfigLoader>();
        return new GenericConfigLoader(fileSystem, logger);
    }
}
