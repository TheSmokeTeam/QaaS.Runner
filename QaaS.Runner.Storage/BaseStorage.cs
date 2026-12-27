using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Runner.Infrastructure;
using QaaS.Runner.Storage.ConfigurationObjects;

namespace QaaS.Runner.Storage;

public abstract class BaseStorage : IStorage
{
    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions IndentedOptions = new(CompactOptions)
    {
        WriteIndented = true,
    };
    private readonly Formatting jsonStorageFormat;

    private protected JsonSerializerOptions Options =>
        jsonStorageFormat == Formatting.Indented ? IndentedOptions : CompactOptions;

    protected BaseStorage(Formatting jsonStorageFormat)
    {
        this.jsonStorageFormat = jsonStorageFormat;
    }

    public Context _context { get; set; } = default!;

    public void Store(ImmutableList<SessionData?>? sessionDataList, string? caseName)
    {
        var logger = _context?.Logger;
        var sessionsToStore = (sessionDataList ?? []).Where(sessionData => sessionData is not null)
            .Select(sessionData => sessionData!)
            .ToList();
        logger?.LogDebug("Preparing {SessionCount} session item(s) for storage in case {CaseName}",
            sessionsToStore.Count, caseName);
        var invalidNames = sessionsToStore
            .Where(sessionData => string.IsNullOrWhiteSpace(sessionData.Name))
            .Select(sessionData => sessionData.Name)
            .ToList();

        if (invalidNames.Count != 0)
            throw new InvalidOperationException("Session data names must be set before storing.");

        StoreSessions(sessionsToStore, caseName);
    }

    private protected virtual void StoreSessions(
        IReadOnlyList<SessionData> sessions,
        string? caseName
    )
    {
        var serialized = sessions
            .Select(session => new KeyValuePair<string, byte[]>(
                BuildStorageFileName(session.Name!),
                SessionDataSerialization.SerializeSessionData(session, Options)
            ))
            .ToList();

        ValidateFileNames(serialized.Select(pair => pair.Key));
        LogSerialized(serialized.Count);
        StoreSerialized(serialized, caseName);
    }

    private protected static void ValidateFileNames(IEnumerable<string> fileNames)
    {
        var duplicateFileNames = fileNames
            .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToList();

        if (duplicateFileNames.Count != 0)
        {
            // Different session names can normalize to the same file name, so fail before writing
            // instead of silently overwriting one session's persisted data with another.
            throw new InvalidOperationException(
                "Multiple session data entries resolve to the same storage file name: " +
                string.Join(", ", duplicateFileNames));
        }
    }

    private protected void LogSerialized(int count) =>
        _context?.Logger.LogDebug(
            "Serialized {SessionCount} session item(s) for storage using format {Formatting}",
            count,
            jsonStorageFormat
        );

    private protected virtual IEnumerable<SessionData> RetrieveSessions(string? caseName) =>
        RetrieveSerialized(caseName)
            .Select(bytes =>
                SessionDataSerialization.DeserializeSessionData(bytes, CompactOptions)
            );

    public ImmutableList<SessionData> Retrieve(string? caseName)
    {
        var logger = _context?.Logger;
        var retrievedSessions = RetrieveSessions(caseName).ToImmutableList();
        logger?.LogDebug("Deserialized {SessionCount} session item(s) retrieved from storage for case {CaseName}",
            retrievedSessions.Count, caseName);
        return retrievedSessions;
    }

    protected abstract void StoreSerialized(
        IList<KeyValuePair<string, byte[]>> sessionFileNameAndSerializedSessionDataItemsToStorePair, string? caseName);

    protected abstract IEnumerable<byte[]> RetrieveSerialized(string? caseName);

    internal static string BuildStorageFileName(string sessionName)
    {
        // Storage file names must go through the same normalization path everywhere so duplicate
        // detection matches the actual file-system layout.
        return $"{FileSystemExtensions.MakeValidFileName(sessionName)}.json";
    }
}
