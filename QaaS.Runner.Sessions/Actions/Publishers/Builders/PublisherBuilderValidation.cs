using System.ComponentModel.DataAnnotations;
using QaaS.Runner.Sessions.Actions;

namespace QaaS.Runner.Sessions.Actions.Publishers.Builders;

/// <summary>
/// Adds protocol-aware chunk validation to publisher configuration.
/// </summary>
public partial class PublisherBuilder : IValidatableObject
{
    /// <summary>
    /// Validates the sender's chunk mode and the ordering and raw frame requirements of Packet replay.
    /// </summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        ArgumentNullException.ThrowIfNull(validationContext);

        var configuredProtocol = GetConfiguration();
        if (configuredProtocol == null)
            yield break;

        var chunkMode = ProtocolChunkSupport.ResolveSenderMode(configuredProtocol);
        var propertyName = ProtocolChunkSupport.GetSenderConfigurationPropertyName(
            configuredProtocol
        );
        if (Chunk == null && chunkMode == ProtocolChunkMode.ChunkOnly)
            yield return new ValidationResult(
                $"The {nameof(Chunk)} field is required when {propertyName} is configured.",
                [nameof(Chunk)]
            );

        if (Chunk != null && chunkMode == ProtocolChunkMode.SingleOnly)
            yield return new ValidationResult(
                $"The {nameof(Chunk)} field must be empty when {propertyName} is configured.",
                [nameof(Chunk)]
            );

        if (Packet == null)
            yield break;

        if (Parallel is { Parallelism: not 1 })
            yield return new ValidationResult(
                "Packet publishing requires sequential chunk sends.",
                [nameof(Parallel)]
            );
        if (Chunk is { ChunkSize: null or <= 0 })
            yield return new ValidationResult(
                "Packet publishing requires a positive Chunk.ChunkSize.",
                [nameof(Chunk)]
            );
        if (Serialize != null)
            yield return new ValidationResult(
                "Packet replay sends raw frames. Omit Serialize.",
                [nameof(Serialize)]
            );
    }
}
