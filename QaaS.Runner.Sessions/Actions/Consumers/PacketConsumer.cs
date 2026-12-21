using Microsoft.Extensions.Logging;
using QaaS.Framework.Policies;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.Protocols.Protocols.Packet;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Framework.Serialization;
using QaaS.Runner.Sessions.Actions.Consumers.Builders;
using QaaS.Runner.Sessions.Extensions;

namespace QaaS.Runner.Sessions.Actions.Consumers;

/// <summary>Collects raw frames after dumpcap has installed the requested capture filter.</summary>
internal sealed class PacketConsumer : BaseConsumer
{
    private readonly IChunkReader _reader;
    private readonly PacketCommunication _packets;
    private PacketStartup? Startup => _packets.Startup;

    internal PacketConsumer(
        ConsumerBuilder builder,
        (IReader? Reader, IChunkReader? ChunkReader) protocol,
        TimeSpan timeout,
        Policy? policies,
        IList<ActionFailure> buildFailures,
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
        _packets = new PacketCommunication(
            Name,
            builder.Packet!.CommandTimeoutSeconds,
            buildFailures
        );
        RunningCommunicationData = _packets;
    }

    internal override void ExportRunningCommunicationData(
        InternalContext context,
        string sessionName
    )
    {
        base.ExportRunningCommunicationData(context, sessionName);
        PacketCommunication.Pair(context.GetRunningSession(sessionName));
    }

    internal override InternalCommunicationData<object> Act()
    {
        try
        {
            _packets.EnsureActionsBuilt();
            if (Startup?.WaitForUpload() == false)
            {
                TerminateConsumer();
                return new InternalCommunicationData<object> { Output = [] };
            }
            return ConnectedProtocolExecution.Run(_reader, () => base.Act(), Logger);
        }
        catch
        {
            Startup?.Abort();
            throw;
        }
    }

    protected override bool InitialConsume(InternalCommunicationData<object> actData)
    {
        Startup?.Ready(() => _reader is not PacketReaderProtocol reader || reader.IsCapturing);
        return true;
    }

    protected override void Consume(InternalCommunicationData<object> actData)
    {
        var frames = _reader is PacketReaderProtocol reader
            ? reader.ReadChunk(TimeoutMs, Startup?.Token ?? CancellationToken.None)
            : _reader.ReadChunk(TimeoutMs);
        foreach (var frame in frames)
        {
            LogData(actData, frame);
            if (Policies?.RunChain() == false)
                break;
        }
    }

    protected override SerializationType? GetCommunicationSerializationType() => null;
}
