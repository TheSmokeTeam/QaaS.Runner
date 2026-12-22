using Microsoft.Extensions.Logging;
using QaaS.Framework.Policies;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.Protocols.Protocols.Packet;
using QaaS.Framework.Serialization;
using QaaS.Runner.Sessions.Actions.Consumers.Builders;
using QaaS.Runner.Sessions.Extensions;

namespace QaaS.Runner.Sessions.Actions.Consumers;

/// <summary>Collects raw frames after dumpcap has installed the requested capture filter.</summary>
internal sealed class PacketConsumer : BaseConsumer
{
    private readonly IChunkReader _reader;
    private readonly PacketCaptureData _capture;

    internal PacketConsumer(
        ConsumerBuilder builder,
        (IReader? Reader, IChunkReader? ChunkReader) protocol,
        TimeSpan timeout,
        Policy? policies,
        ILogger logger
    )
        : base(
            builder.Name!,
            timeout,
            null,
            builder.Stage,
            policies,
            builder.DataFilter,
            null,
            null,
            logger
        )
    {
        if (timeout <= TimeSpan.Zero)
            throw new InvalidOperationException("Packet requires a positive TimeoutMs.");
        if (builder.Deserialize != null || protocol.Reader != null || protocol.ChunkReader == null)
            throw new InvalidOperationException(
                "Packet requires a raw chunk reader without Deserialize."
            );
        _reader = protocol.ChunkReader;
        _capture = new PacketCaptureData(() =>
            _reader is not PacketReaderProtocol reader || reader.IsCapturing
        )
        {
            Name = Name,
        };
        RunningCommunicationData = _capture;
    }

    internal override InternalCommunicationData<object> Act()
    {
        try
        {
            return ConnectedProtocolExecution.Run(_reader, () => base.Act(), Logger);
        }
        finally
        {
            _capture.MarkStopped();
        }
    }

    protected override bool InitialConsume(InternalCommunicationData<object> actData)
    {
        _capture.MarkReady();
        return true;
    }

    protected override void Consume(InternalCommunicationData<object> actData)
    {
        foreach (var frame in _reader.ReadChunk(TimeoutMs))
        {
            LogData(actData, frame);
            if (Policies?.RunChain() == false)
                break;
        }
    }

    protected override SerializationType? GetCommunicationSerializationType() => null;
}
