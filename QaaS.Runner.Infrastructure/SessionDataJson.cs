using System.Runtime.CompilerServices;
using System.Text.Json;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.SessionDataObjects;

[assembly: InternalsVisibleTo("QaaS.Runner.Storage")]

namespace QaaS.Runner.Infrastructure;

/// <summary>
/// Adapts the SDK's byte-array session format to streams. Keep the SDK wire types and
/// communication serializers so stored sessions and reporter attachments stay interchangeable.
/// </summary>
internal static class SessionDataJson
{
    internal static SerializedSessionData Prepare(SessionData session) =>
        new()
        {
            Name = session.Name,
            UtcStartTime = session.UtcStartTime,
            UtcEndTime = session.UtcEndTime,
            SessionFailures = session.SessionFailures,
            Inputs = session
                .Inputs?.Select(SessionDataSerialization.SerializeCommunicationData)
                .ToList(),
            Outputs = session
                .Outputs?.Select(SessionDataSerialization.SerializeCommunicationData)
                .ToList(),
        };

    internal static SessionData Read(Stream stream, JsonSerializerOptions options)
    {
        // The span overload used by the SDK rejects a UTF-8 preamble. Stream deserialization
        // silently consumes one, so reject it before parsing to retain the file contract.
        if (stream.ReadByte() == 0xef)
            throw new JsonException("Expected session JSON without a UTF-8 preamble.");
        stream.Position = 0;

        var data =
            JsonSerializer.Deserialize<SerializedSessionData>(stream, options)
            ?? throw new ArgumentException(
                "Received null when attempting to deserialize session data"
            );
        return new SessionData
        {
            Name = data.Name,
            UtcStartTime = data.UtcStartTime,
            UtcEndTime = data.UtcEndTime,
            SessionFailures = data.SessionFailures,
            Inputs = data
                .Inputs?.Select(SessionDataSerialization.DeserializeCommunicationData)
                .ToList(),
            Outputs = data
                .Outputs?.Select(SessionDataSerialization.DeserializeCommunicationData)
                .ToList(),
        };
    }
}
