using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using QaaS.Framework.Serialization;
using Qaas.Mocker.CommunicationObjects.ConfigurationObjects.Command;

namespace QaaS.Runner.Sessions.ConfigurationObjects;

public record ConsumeCommandConfig : Consume
{
    [Description(
        "Maximum items removed per Redis LPOP. The default of 1 works with older Redis servers. Larger batches need Redis 6.2 or later and remove the entire batch before deserialization or filtering."
    )]
    [DefaultValue(1)]
    [Range(1, int.MaxValue)]
    public int PopBatchSize { get; set; } = 1;

    [Description(
        "Milliseconds to pause after an empty Redis pop. Zero polls continuously. A positive interval reduces idle requests but can delay a new arrival. The idle timeout still applies."
    )]
    [DefaultValue(0)]
    [Range(0, int.MaxValue)]
    public int PollIntervalMs { get; set; }

    [Description("The deserializer to use to deserialize the consumed input data received by the mocker")]
    [DefaultValue(null)]
    public DeserializeConfig? InputDeserialize { get; internal set; }
    [Description("The deserializer to use to deserialize the consumed output data published by the mocker")]
    [DefaultValue(null)]
    public DeserializeConfig? OutputDeserialize { get; internal set; }
    public DeserializeConfig? ReadInputDeserialize() => InputDeserialize;

    public DeserializeConfig? ReadOutputDeserialize() => OutputDeserialize;
}
