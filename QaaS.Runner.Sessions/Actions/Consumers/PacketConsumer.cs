using Microsoft.Extensions.Logging;
using QaaS.Framework.Policies;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.Protocols.Protocols.Packet;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.CommunicationDataObjects;
using QaaS.Framework.Serialization;
using QaaS.Runner.Sessions.Extensions;

namespace QaaS.Runner.Sessions.Actions.Consumers;

/// <summary>Collects raw frames after dumpcap has installed the requested capture filter.</summary>
internal sealed class PacketConsumer : BaseConsumer
{
    private readonly IChunkReader _reader;
    internal PacketStartup? Startup { get; set; }

    internal PacketConsumer(
        string name,
        IChunkReader reader,
        TimeSpan timeout,
        int stage,
        Policy? policies,
        DataFilter filter,
        ILogger logger
    )
        : base(name, timeout, null, stage, policies, filter, null, null, logger)
    {
        _reader = reader;
        RunningCommunicationData = new RunningCommunicationData<object>
        {
            Name = name,
            SerializationType = null,
        };
    }

    internal override InternalCommunicationData<object> Act()
    {
        try
        {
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
