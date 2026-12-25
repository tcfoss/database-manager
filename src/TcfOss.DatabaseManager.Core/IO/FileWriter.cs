using System.Globalization;
using System.IO.Abstractions;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.Errors;

namespace TcfOss.DatabaseManager.Core.IO;

public partial class FileWriter(IFileSystem fileSystem, ILogger<FileWriter> logger) : IWriteFiles
{
    private readonly IFileSystem _fileSystem = fileSystem;
    private readonly ILogger<FileWriter> _logger = logger;
    private static readonly Regex s_existingBakRegex = GetExistingBakRegex();

    public void RenameExistingFile(string filePath)
    {
        string? directory = _fileSystem.Path.GetDirectoryName(_fileSystem.Path.GetFullPath(filePath));
        if (directory == null || !_fileSystem.Directory.Exists(directory))
        {
            s_logCouldNotDetermineDirectory(_logger, filePath, null);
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

        _fileSystem.File.Move(filePath, newFilePath);
        s_logRenamedExistingFile(_logger, filePath, newFilePath, null);
    }

    public void CreateDirectory(string path)
    {
        _fileSystem.Directory.CreateDirectory(path);
    }

    public string? GetNextBackupExtension(string directory, string fileName)
    {
        string filePath = _fileSystem.Path.Combine(directory, fileName);
        if (!_fileSystem.File.Exists(filePath))
        {
            s_logFileNotFound(_logger, filePath, null);
            return null;
        }

        int? lastBakNumber = _fileSystem.Directory.GetFiles(directory, $"{fileName}.bak.*")
            .Select(fn => s_existingBakRegex.Match(_fileSystem.Path.GetFileName(fn)))
            .Where(m => m.Success)
            .Select(m => Convert.ToInt32(m.Groups[2].Value, CultureInfo.InvariantCulture))
            .OrderByDescending(n => n)
            .FirstOrDefault();

        int nextBakNumber = (lastBakNumber ?? 0) + 1;

        return $".bak.{nextBakNumber}";
    }

    public void WriteTextToFile(string filePath, string text, FileExistsAction fileExistsAction)
    {
        if (_fileSystem.File.Exists(filePath))
        {
            Action action = fileExistsAction switch
            {
                FileExistsAction.Skip => () => s_logFileExistsSkippingWrite(_logger, filePath, null),
                FileExistsAction.Rename => () => RenameExistingFile(filePath),
                FileExistsAction.Overwrite => NoOp,
                FileExistsAction.Error => () => throw new CommandException.FileExists(filePath),
                _ => throw new ArgumentOutOfRangeException(nameof(fileExistsAction), fileExistsAction, null)
            };

            action();

            if (fileExistsAction == FileExistsAction.Skip)
            {
                return;
            }
        }

        _fileSystem.File.WriteAllText(filePath, text);
    }

    public TextWriter? GetFileStreamWriter(string filePath, FileExistsAction fileExistsAction)
    {
        if (_fileSystem.File.Exists(filePath))
        {
            Action action = fileExistsAction switch
            {
                FileExistsAction.Skip => () => s_logFileExistsSkippingWrite(_logger, filePath, null),
                FileExistsAction.Rename => () => RenameExistingFile(filePath),
                FileExistsAction.Overwrite => NoOp,
                FileExistsAction.Error => () => throw new CommandException.FileExists(filePath),
                _ => throw new ArgumentOutOfRangeException(nameof(fileExistsAction), fileExistsAction, null)
            };

            action();

            if (fileExistsAction == FileExistsAction.Skip)
            {
                return null;
            }
        }

        return _fileSystem.File.CreateText(filePath);
    }

    public TextWriter GetFileStreamWriter(string filePath)
    {
        return GetFileStreamWriter(filePath, FileExistsAction.Error)!;
    }

    private static void NoOp()
    {
        // Don't do anything. This is to work around what I think is a bug in dotnet-format
    }

    [GeneratedRegex(@"^(.+)\.bak\.(\d+)$", RegexOptions.Compiled)]
    private static partial Regex GetExistingBakRegex();

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Renamed existing file '{FilePath}' to '{NewFilePath}'")]
    private static partial void s_logRenamedExistingFile(ILogger logger, string filePath, string newFilePath, Exception? ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Could not determine directory for file: {FilePath}")]
    private static partial void s_logCouldNotDetermineDirectory(ILogger logger, string filePath, Exception? ex);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "File not found: {FilePath}")]
    private static partial void s_logFileNotFound(ILogger logger, string filePath, Exception? ex);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "File '{FilePath}' already exists. Skipping write.")]
    private static partial void s_logFileExistsSkippingWrite(ILogger logger, string filePath, Exception? ex);
}
