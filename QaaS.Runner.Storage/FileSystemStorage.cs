using System.IO.Abstractions;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using QaaS.Framework.Configurations.CommonConfigurationObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Runner.Infrastructure;
using QaaS.Runner.Storage.ConfigurationObjects;

namespace QaaS.Runner.Storage;

public class FileSystemStorage : BaseStorage
{
    private const string StagingPrefix = ".qaas-";
    private const string StagingSuffix = ".tmp";
    private readonly FilesInFileSystemConfig _configuration;
    private readonly IFileSystem _fileSystem;

    public FileSystemStorage(FilesInFileSystemConfig configuration, IFileSystem fileSystem,
        Formatting jsonStorageFormat) : base(jsonStorageFormat)
    {
        _fileSystem = fileSystem;
        _configuration = configuration;
    }

    // Subclasses and custom file systems may intercept the original byte-array methods.
    private bool CanStream =>
        GetType() == typeof(FileSystemStorage) && _fileSystem.GetType() == typeof(FileSystem);

    private protected override void StoreSessions(
        IReadOnlyList<SessionData> sessions,
        string? caseName
    )
    {
        if (!CanStream || sessions.Count == 0)
        {
            base.StoreSessions(sessions, caseName);
            return;
        }

        var names = sessions.Select(session => BuildStorageFileName(session.Name!)).ToArray();
        ValidateFileNames(names);
        var directory = GetDirectoryFullPath(caseName);
        var destinations = names
            .Select(name => Infrastructure.FileSystemExtensions.CombineUnderRoot(directory, name))
            .ToArray();
        // Replacing an existing file may be allowed even when creating siblings is not.
        // Use the original overwrite path, which preserves links and needs no second file.
        if (destinations.Any(_fileSystem.File.Exists))
        {
            base.StoreSessions(sessions, caseName);
            return;
        }

        var staged = new List<(string Temporary, string Destination)>(sessions.Count);
        try
        {
            // As with the byte-array path, serialize the entire batch before publishing a file.
            for (var i = 0; i < sessions.Count; i++)
            {
                var data = SessionDataJson.Prepare(sessions[i]);
                if (i == 0)
                    _fileSystem.Directory.CreateDirectory(directory);
                var temporary = Path.Join(
                    directory,
                    $"{StagingPrefix}{Guid.NewGuid():N}{StagingSuffix}"
                );
                using var stream = _fileSystem.File.Open(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None
                );
                staged.Add((temporary, destinations[i]));
                JsonSerializer.Serialize(stream, data, Options);
            }

            LogSerialized(sessions.Count);
            _context.Logger.LogInformation(
                "Storing {SessionCount} session data item(s) in directory {DirectoryPath}",
                sessions.Count,
                directory
            );

            foreach (var (temporary, destination) in staged)
            {
                _context.Logger.LogDebug(
                    "Writing session data file {SessionDataFilePath}",
                    destination
                );
                Publish(temporary, destination);
            }
        }
        catch
        {
            // A failed cleanup must not hide the original serialization or write error.
            foreach (var (temporary, _) in staged)
            {
                try
                {
                    _fileSystem.File.Delete(temporary);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    _context.Logger.LogWarning(
                        error,
                        "Failed to remove staged session file {TemporaryPath}",
                        temporary
                    );
                }
            }
            throw;
        }
    }

    private void Publish(string temporary, string destination)
    {
        try
        {
            _fileSystem.File.Move(temporary, destination);
        }
        catch (IOException) when (_fileSystem.Path.Exists(destination))
        {
            // The path was created during serialization. Use the original write operation
            // to preserve links, permissions and the error for a directory at this path.
            _fileSystem.File.WriteAllBytes(destination, _fileSystem.File.ReadAllBytes(temporary));
            _fileSystem.File.Delete(temporary);
        }
    }

    private protected override IEnumerable<SessionData> RetrieveSessions(string? caseName) =>
        CanStream ? FindFiles(caseName).Select(ReadSession) : base.RetrieveSessions(caseName);

    private SessionData ReadSession(string path)
    {
        using var stream = _fileSystem.File.OpenRead(path);
        return SessionDataJson.Read(stream, Options);
    }

    protected override void StoreSerialized(
        IList<KeyValuePair<string, byte[]>> sessionFileNameAndSerializedSessionDataItemsToStorePair, string? caseName)
    {
        var directoryFullPath = GetDirectoryFullPath(caseName);
        _context.Logger.LogInformation(
            "Storing {SessionCount} session data item(s) in directory {DirectoryPath}",
            sessionFileNameAndSerializedSessionDataItemsToStorePair.Count, directoryFullPath);

        foreach (var fileNameSerializedSessionDataPair in sessionFileNameAndSerializedSessionDataItemsToStorePair)
        {
            var sessionDataFilePath =
                Infrastructure.FileSystemExtensions.CombineUnderRoot(directoryFullPath,
                    fileNameSerializedSessionDataPair.Key);
            var sessionDataDirectoryPath = Path.GetDirectoryName(sessionDataFilePath) ?? directoryFullPath;
            // Check if the directory needed to write the session data to exists, if not create it!
            if (!_fileSystem.Directory.Exists(sessionDataDirectoryPath))
                _fileSystem.Directory.CreateDirectory(sessionDataDirectoryPath);

            _context.Logger.LogDebug("Writing session data file {SessionDataFilePath}", sessionDataFilePath);
            _fileSystem.File.WriteAllBytes(sessionDataFilePath, fileNameSerializedSessionDataPair.Value);
        }
    }

    protected override IEnumerable<byte[]> RetrieveSerialized(string? caseName) =>
        FindFiles(caseName).Select(file => _fileSystem.File.ReadAllBytes(file));

    private string[] FindFiles(string? caseName)
    {
        var directoryFullPath = GetDirectoryFullPath(caseName);
        if (!_fileSystem.Directory.Exists(directoryFullPath))
        {
            _context.Logger.LogWarning("Storage directory {DirectoryPath} was not found during retrieval. Returning no session data.",
                directoryFullPath);
            return [];
        }

        var files = _fileSystem.Directory.GetFiles(directoryFullPath,
            _configuration.SearchPattern, SearchOption.AllDirectories);
        // An interrupted writer can leave an incomplete batch visible to wildcard searches.
        if (CanStream)
            files = files.Where(path => !IsStagingFile(Path.GetFileName(path))).ToArray();
        _context.Logger.LogInformation("Found {FileCount} file(s) to retrieve from {DirectoryPath}",
            files.Length, directoryFullPath);
        return files;
    }

    private static bool IsStagingFile(string name) =>
        name.Length == StagingPrefix.Length + 32 + StagingSuffix.Length
        && name.StartsWith(StagingPrefix, StringComparison.Ordinal)
        && name.EndsWith(StagingSuffix, StringComparison.Ordinal)
        && Guid.TryParseExact(name.AsSpan(StagingPrefix.Length, 32), "N", out _);

    private string GetDirectoryFullPath(string? caseName)
    {
        var configuredDirectory = CaseStorageHandler.HandleCaseWithFileSystem(_configuration, caseName);
        return Path.GetFullPath(Path.IsPathRooted(configuredDirectory)
            ? configuredDirectory
            : Path.Combine(Environment.CurrentDirectory, configuredDirectory));
    }
}
