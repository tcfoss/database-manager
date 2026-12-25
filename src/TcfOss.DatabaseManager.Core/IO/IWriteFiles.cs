namespace TcfOss.DatabaseManager.Core.IO;

// Interface also provided for library usage
// ReSharper disable UnusedMemberInSuper.Global
public interface IWriteFiles
{
    public void RenameExistingFile(string filePath);

    public void CreateDirectory(string path);

    public void WriteTextToFile(string filePath, string text, FileExistsAction fileExistsAction);

    public TextWriter? GetFileStreamWriter(string filePath, FileExistsAction fileExistsAction);

    public TextWriter GetFileStreamWriter(string filePath);

    public string? GetNextBackupExtension(string directory, string fileName);
}
