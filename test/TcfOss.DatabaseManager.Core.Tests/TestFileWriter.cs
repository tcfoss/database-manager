using TcfOss.DatabaseManager.Core.IO;

namespace TcfOss.DatabaseManager.Core.Tests;

public class TestFileWriter : IWriteFiles
{
    public List<string> Directories { get; } = [];
    public Dictionary<string, string> Files { get; } = [];

    public void Initialize(Dictionary<string, string> initialFiles)
    {
        foreach (var kvp in initialFiles)
        {
            string directory = Path.GetDirectoryName(kvp.Key)!;
            CreateDirectory(directory);
            Files[kvp.Key] = kvp.Value;
        }
    }

    public void RenameExistingFile(string filePath)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (directory == null || !Directories.Contains(directory))
        {
            throw new DirectoryNotFoundException($"Directory for file '{filePath}' not found.");
        }
        string fileName = Path.GetFileName(filePath);

        string? nextBakExtension = GetNextBackupExtension(directory, fileName);
        if (nextBakExtension == null)
        {
            return;
        }
        string newFileName = $"{fileName}{nextBakExtension}";
        string newFilePath = Path.Combine(directory, newFileName);

        var body = Files[filePath];
        Files.Remove(filePath);
        Files[newFilePath] = body;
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
        string filePath = Path.Combine(directory, fileName);
        if (!Files.ContainsKey(filePath))
        {
            return null;
        }

        int? lastBakNumber = Files.Keys.Where(path => path.StartsWith(directory))
            .Select(path => Path.GetExtension(path))
            .Where(ext => ext.StartsWith(".bak"))
            .Select(ext => int.TryParse(ext.AsSpan(4), out int n) ? n : (int?)null)
            .Where(n => n.HasValue)
            .DefaultIfEmpty(0)
            .Max();

        return $".bak{lastBakNumber + 1}";
    }
}
