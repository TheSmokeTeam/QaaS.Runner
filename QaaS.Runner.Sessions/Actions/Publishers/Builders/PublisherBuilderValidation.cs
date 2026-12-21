using System.ComponentModel.DataAnnotations;
using QaaS.Framework.Protocols.ConfigurationObjects.Packet;
using QaaS.Runner.Sessions.Actions;

namespace QaaS.Runner.Sessions.Actions.Publishers.Builders;

/// <summary>
/// Adds protocol-aware chunk validation to publisher configuration.
/// </summary>
public partial class PublisherBuilder : IValidatableObject
{
    /// <summary>
    /// Validates that the configured sender protocol and the optional <c>Chunk</c> section agree on the same
    /// communication mode.
    /// </summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        ArgumentNullException.ThrowIfNull(validationContext);

        var configuredProtocol = GetConfiguration();
        if (configuredProtocol == null)
        {
            return [];
        }

        if (Packet != null && Serialize != null)
            return
            [
                new ValidationResult(
                    "Packet carries raw frame bytes. Omit Serialize.",
                    [nameof(Serialize)]
                ),
            ];
        if (Packet != null && Chunk != null && Chunk.ChunkSize is null or <= 0)
            return
            [
                new ValidationResult(
                    "Packet requires a positive Chunk.ChunkSize.",
                    [nameof(Chunk)]
                ),
            ];

        var chunkMode = ProtocolChunkSupport.ResolveSenderMode(configuredProtocol);
        var propertyName = ProtocolChunkSupport.GetSenderConfigurationPropertyName(
            configuredProtocol
        );
        if (configuredProtocol is PacketSenderConfig && Parallel?.Parallelism is > 1)
        {
            return
            [
                new ValidationResult(
                    "Packet publishing requires sequential chunk sends; omit Parallel or set Parallelism to 1.",
                    [nameof(Parallel)]
                ),
            ];
        }

        if (Chunk == null && chunkMode == ProtocolChunkMode.ChunkOnly)
        {
            return
            [
                new ValidationResult(
                    $"The {nameof(Chunk)} field is required when {propertyName} is configured.",
                    [nameof(Chunk)]
                ),
            ];
        }

        if (Chunk != null && chunkMode == ProtocolChunkMode.SingleOnly)
        {
            return
            [
                new ValidationResult(
                    $"The {nameof(Chunk)} field must be empty when {propertyName} is configured.",
                    [nameof(Chunk)]
                ),
            ];
        }

        return [];
    }
}
