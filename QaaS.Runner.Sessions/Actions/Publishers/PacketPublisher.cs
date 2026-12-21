using Microsoft.Extensions.Logging;
using QaaS.Framework.Policies;
using QaaS.Framework.Protocols.ConfigurationObjects.Packet;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.Protocols.Protocols.Packet;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Framework.Serialization;
using QaaS.Runner.Sessions.Actions.Publishers.Builders;
using QaaS.Runner.Sessions.Extensions;

namespace QaaS.Runner.Sessions.Actions.Publishers;

/// <summary>Publishes ordered packet bursts with the standard source and policy lifecycle.</summary>
internal sealed class PacketPublisher : BasePublisher
{
    private readonly PacketSenderConfig _config;
    private readonly IChunkSender _sender;
    private readonly int _size;
    private readonly long? _maxBytes;
    private long _sent;
    private readonly PacketCommunication _packets;
    private PacketStartup? Startup => _packets.Startup;

    internal PacketPublisher(
        PublisherBuilder builder,
        (ISender? Sender, IChunkSender? ChunkSender) protocol,
        IList<ActionFailure> buildFailures,
        ILogger logger
    )
        : base(
            builder.Name!,
            builder.Stage,
            builder.DataFilter,
            builder.DataSourceNames,
            builder.DataSourcePatterns,
            null,
            builder.Iterations,
            builder.Loop,
            builder.SleepTimeMs,
            null,
            PolicyBuilder.BuildPolicies(builder.Policies),
            logger
        )
    {
        _config = builder.Packet!;
        if (builder.Parallel?.Parallelism > 1)
            throw new InvalidOperationException(
                "Packet publishing requires sequential chunk sends."
            );
        if (builder.Serialize != null || protocol.Sender != null || protocol.ChunkSender == null)
            throw new InvalidOperationException(
                "Packet requires a raw chunk sender without Serialize."
            );
        _sender = protocol.ChunkSender;
        _size = builder.Chunk?.ChunkSize is > 0
            ? builder.Chunk.ChunkSize.Value
            : throw new ArgumentException("Packet publishing requires a positive Chunk.ChunkSize.");
        _maxBytes = builder.Chunk.MaxBytes;
        _packets = new PacketCommunication(Name, _config.CommandTimeoutSeconds, buildFailures);
        RunningCommunicationData = _packets;
    }

    internal override void ExportRunningCommunicationData(
        InternalContext context,
        string sessionName
    )
    {
        InitializeIterableSerializableSaveIterator(
            context.ExecutionData.SessionDatas,
            context.ExecutionData.DataSources
        );
        base.ExportRunningCommunicationData(context, sessionName);
        PacketCommunication.Pair(context.GetRunningSession(sessionName));
    }

    protected override SerializationType? GetCommunicationSerializationType() => null;

    internal override InternalCommunicationData<object> Act()
    {
        try
        {
            _packets.EnsureActionsBuilt();
            Startup?.Token.ThrowIfCancellationRequested();
            return ConnectedProtocolExecution.Run(_sender, () => base.Act(), Logger);
        }
        catch
        {
            Startup?.Abort();
            throw;
        }
    }

    protected override bool Publish(InternalCommunicationData<object> actData)
    {
        var transport = _sender as PacketSenderProtocol;
        if (transport?.ReplayComplete == true)
            return false;
        var source = IterableSerializableSaveIterator.IterateWithOriginal();
        var limit = PacketSenderProtocol.GetReplayLimit(_config);
        if (limit is { } max && max - _sent < int.MaxValue)
            source = source.Take((int)(max - _sent));

        // One continuous replay avoids restarting tcpreplay between batches that have no pause or policy.
        var size =
            _config.BurstPauseMs == 0 && Policies == null && _maxBytes == null
                ? int.MaxValue
                : _size;
        var hadFrames = false;
        foreach (var chunk in ByteBoundedChunks.Create(source, size, _maxBytes))
        {
            hadFrames = true;
            var sent = Send(chunk.Select(item => item.Serialized));
            if (
                sent.Count > chunk.Length
                || (sent.Count < chunk.Length && transport?.ReplayComplete != true)
            )
                throw new IOException(
                    $"Packet publisher {Name} received an unexpected replay count."
                );
            foreach (var item in sent)
                LogData(actData, item);
            _sent += sent.Count;
            if (
                Policies?.RunChain() == false
                || _sent >= limit
                || transport?.ReplayComplete == true
            )
                return false;
        }
        if (_sent == 0)
            Startup?.NoFrames();
        return hadFrames;
    }

    private IReadOnlyList<DetailedData<object>> Send(IEnumerable<Data<object>> frames)
    {
        var token = Startup?.Token ?? CancellationToken.None;
        token.ThrowIfCancellationRequested();

        if (_sender is PacketSenderProtocol transport)
            return transport.SendChunk(
                frames,
                Startup == null ? null : Startup.WaitForCapture,
                token
            );

        // An in-process sender has no upload step, so wait immediately before its first send.
        if (_sent == 0)
            Startup?.WaitForCapture();
        return _sender.SendChunk(frames).ToArray();
    }

    public override void Dispose()
    {
        Startup?.Dispose();
        base.Dispose();
    }
}
