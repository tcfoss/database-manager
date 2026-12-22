using TcfOss.DatabaseManager.Core.IO;

namespace TcfOss.DatabaseManager.Core.Tests;

public class TestFileWriter : IWriteFiles
{
    public List<string> Directories { get; } = [];
    public Dictionary<string, string> Files { get; } = [];

    public void RenameExistingFile(string filePath)
    {
        throw new NotSupportedException();
    }

    public void CreateDirectory(string path)
    {
        if (!Directories.Contains(path))
        {
            Directories.Add(path);
        }
    }

    public void WriteTextToFile(string filePath, string text, FileExistsAction fileExistsAction)
    {
        Assert.Contains(Path.GetDirectoryName(filePath), Directories);
        Files.Add(filePath, text);
    }

    public TextWriter? GetFileStreamWriter(string filePath, FileExistsAction fileExistsAction)
    {
        return new TestStringWriter(val => Files[filePath] = val);
    }

    public TextWriter GetFileStreamWriter(string filePath)
    {
        return GetFileStreamWriter(filePath, FileExistsAction.Error)!;
    }

    public string? GetNextBackupExtension(string directory, string fileName)
    {
        throw new NotSupportedException();
    }
}
