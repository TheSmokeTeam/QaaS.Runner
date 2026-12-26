using System.ComponentModel.DataAnnotations;
using QaaS.Runner.Sessions.Actions.Consumers.Builders;
using QaaS.Runner.Sessions.Actions.Publishers.Builders;

namespace QaaS.Runner.Sessions.Actions;

/// <summary>Validates the action settings required by Packet transport.</summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class PacketActionSettingsAttribute : ValidationAttribute
{
    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        if (value == null)
            return ValidationResult.Success;

        return validationContext.ObjectInstance switch
        {
            PublisherBuilder { Parallel.Parallelism: not 1 } => new ValidationResult(
                "Packet publishing requires sequential chunk sends.",
                [nameof(PublisherBuilder.Parallel)]
            ),
            PublisherBuilder { Chunk: { ChunkSize: null or <= 0 } } => new ValidationResult(
                "Packet publishing requires a positive Chunk.ChunkSize.",
                [nameof(PublisherBuilder.Chunk)]
            ),
            ConsumerBuilder { TimeoutMs: null or <= 0 } => new ValidationResult(
                "Packet requires a positive TimeoutMs.",
                [nameof(ConsumerBuilder.TimeoutMs)]
            ),
            _ => ValidationResult.Success,
        };
    }
}
