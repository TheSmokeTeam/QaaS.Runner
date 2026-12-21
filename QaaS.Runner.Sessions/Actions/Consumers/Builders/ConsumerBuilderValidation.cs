using System.ComponentModel.DataAnnotations;
using QaaS.Runner.Sessions.Actions;

namespace QaaS.Runner.Sessions.Actions.Consumers.Builders;

/// <summary>
/// Adds protocol-aware chunk validation to consumer configuration.
/// </summary>
public partial class ConsumerBuilder : IValidatableObject
{
    /// <summary>
    /// Validates that the configured reader protocol resolves to a deterministic consumer mode.
    /// </summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        ArgumentNullException.ThrowIfNull(validationContext);

        var configuredProtocol = GetConfiguration();
        if (configuredProtocol == null)
        {
            return [];
        }

        if (ValidatePacket() is { } error)
            return [error];

        var chunkMode = ProtocolChunkSupport.ResolveReaderMode(configuredProtocol);
        if (chunkMode != ProtocolChunkMode.SingleOrChunk)
        {
            return [];
        }

        var propertyName = ProtocolChunkSupport.GetReaderConfigurationPropertyName(
            configuredProtocol
        );
        return
        [
            new ValidationResult(
                $"The {propertyName} field is ambiguous because the configured protocol supports both single and chunk reading, but consumer configuration does not expose a chunk selection option.",
                [propertyName]
            ),
        ];
    }

    private ValidationResult? ValidatePacket()
    {
        if (Packet == null)
            return null;
        if (TimeoutMs is null or <= 0)
            return new ValidationResult(
                "Packet requires a positive TimeoutMs.",
                [nameof(TimeoutMs)]
            );
        if (Deserialize != null)
            return new ValidationResult(
                "Packet carries raw frame bytes. Omit Deserialize.",
                [nameof(Deserialize)]
            );
        return null;
    }
}
