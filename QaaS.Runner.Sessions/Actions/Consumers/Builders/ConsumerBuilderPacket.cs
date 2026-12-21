using System.ComponentModel;
using QaaS.Framework.Configurations.CustomValidationAttributes;
using QaaS.Framework.Protocols.ConfigurationObjects.Packet;

namespace QaaS.Runner.Sessions.Actions.Consumers.Builders;

public partial class ConsumerBuilder
{
    private bool InvalidTimeoutMs => TimeoutMs is null or <= 0;

    /// <summary>Packet capture configuration for the bench consumer.</summary>
    /// <qaas-docs group="Configuration as Code" subgroup="Consumers" />
    [NullIfAny(nameof(InvalidTimeoutMs), true)]
    [RequiredOrNullBasedOnOtherFieldsConfiguration([nameof(Deserialize)], false)]
    [Description("Captures raw packets from a bench NIC over SSH")]
    public PacketReaderConfig? Packet { get; internal set; }
}
