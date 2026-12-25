using System.IO.Abstractions.TestingHelpers;

namespace TcfOss.DatabaseManager.Core.Tests.Fixtures;

public static class IoHelpers
{
    public static void Initialize(this MockFileSystem fs, Dictionary<string, string> files)
    {
        foreach (var (filePath, content) in files)
        {
            fs.AddFile(filePath, content);
        }
    }
}
