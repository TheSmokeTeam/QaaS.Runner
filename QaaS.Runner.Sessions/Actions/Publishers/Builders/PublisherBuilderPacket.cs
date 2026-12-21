using System.ComponentModel;
using QaaS.Framework.Configurations.CustomValidationAttributes;
using QaaS.Framework.Protocols.ConfigurationObjects.Packet;

namespace QaaS.Runner.Sessions.Actions.Publishers.Builders;

public partial class PublisherBuilder
{
    private bool HasParallelWorkers => Parallel?.Parallelism > 1;
    private bool InvalidChunkSize => Chunk != null && Chunk.ChunkSize is null or <= 0;

    /// <summary>Packet replay configuration for the bench publisher.</summary>
    /// <qaas-docs group="Configuration as Code" subgroup="Publishers" />
    [NullIfAny([nameof(HasParallelWorkers), nameof(InvalidChunkSize)], true, true)]
    [RequiredOrNullBasedOnOtherFieldsConfiguration([nameof(Serialize)], false)]
    [Description("Replays raw packets through a bench NIC over SSH")]
    public PacketSenderConfig? Packet { get; internal set; }
}
