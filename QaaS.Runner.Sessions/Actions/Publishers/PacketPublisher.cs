using Microsoft.Extensions.Logging;
using QaaS.Framework.Policies;
using QaaS.Framework.Protocols.ConfigurationObjects.Packet;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.Protocols.Protocols.Packet;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.Session.CommunicationDataObjects;
using QaaS.Framework.SDK.Session.DataObjects;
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
    internal PacketStartup? Startup { get; set; }

    internal PacketPublisher(PublisherBuilder builder, IChunkSender sender, ILogger logger)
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
        _sender = sender;
        _size = builder.Chunk?.ChunkSize is > 0
            ? builder.Chunk.ChunkSize.Value
            : throw new ArgumentException("Packet publishing requires a positive Chunk.ChunkSize.");
        _maxBytes = builder.Chunk.MaxBytes;
        RunningCommunicationData = new RunningCommunicationData<object>
        {
            Name = Name,
            SerializationType = null,
        };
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
    }

    protected override SerializationType? GetCommunicationSerializationType() => null;

    internal override InternalCommunicationData<object> Act()
    {
        try
        {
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
        var limit = _config.GetReplayLimit();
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
            var token = Startup?.Token ?? CancellationToken.None;
            token.ThrowIfCancellationRequested();
            var frames = chunk.Select(item => item.Serialized);
            IReadOnlyList<DetailedData<object>> sent;
            if (transport != null)
                sent = transport.SendChunk(
                    frames,
                    Startup == null ? null : Startup.WaitForCapture,
                    token
                );
            else
            {
                // Custom in-process chunk senders have no separate file staging step.
                if (_sent == 0)
                    Startup?.WaitForCapture();
                sent = _sender.SendChunk(frames).ToArray();
            }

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

    public override void Dispose()
    {
        Startup?.Dispose();
        base.Dispose();
    }
}
