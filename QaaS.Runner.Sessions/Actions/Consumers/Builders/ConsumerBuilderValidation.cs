using System.ComponentModel.DataAnnotations;
using QaaS.Runner.Sessions.Actions;

namespace QaaS.Runner.Sessions.Actions.Consumers.Builders;

/// <summary>
/// Adds protocol-aware chunk validation to consumer configuration.
/// </summary>
public partial class ConsumerBuilder : IValidatableObject
{
    /// <summary>
    /// Validates the reader's consumption mode and the timeout and raw frame requirements of Packet capture.
    /// </summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        ArgumentNullException.ThrowIfNull(validationContext);

        var configuredProtocol = GetConfiguration();
        if (configuredProtocol == null)
            yield break;

        var chunkMode = ProtocolChunkSupport.ResolveReaderMode(configuredProtocol);
        if (chunkMode == ProtocolChunkMode.SingleOrChunk)
        {
            var propertyName = ProtocolChunkSupport.GetReaderConfigurationPropertyName(
                configuredProtocol
            );
            yield return new ValidationResult(
                $"The {propertyName} field is ambiguous because the configured protocol supports both single and chunk reading, but consumer configuration does not expose a chunk selection option.",
                [propertyName]
            );
        }

        if (Packet == null)
            yield break;

        if (TimeoutMs is not > 0)
            yield return new ValidationResult(
                "Packet requires a positive TimeoutMs.",
                [nameof(TimeoutMs)]
            );
        if (Deserialize != null)
            yield return new ValidationResult(
                "Packet capture returns raw frames. Omit Deserialize.",
                [nameof(Deserialize)]
            );
    }
}
