using System.Collections.Concurrent;
using System.Collections.Immutable;
using Moq;
using NUnit.Framework;
using QaaS.Framework.Policies;
using QaaS.Framework.Protocols.ConfigurationObjects.Packet;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Hooks.Generator;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.SDK.Session.MetaDataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Framework.Serialization;
using QaaS.Runner.Sessions.Actions.Consumers;
using QaaS.Runner.Sessions.Actions.Consumers.Builders;
using QaaS.Runner.Sessions.Actions.Publishers;
using QaaS.Runner.Sessions.Actions.Publishers.Builders;
using QaaS.Runner.Sessions.ConfigurationObjects;
using QaaS.Runner.Sessions.RuntimeOverrides;
using QaaS.Runner.Sessions.Session.Builders;
using QaaS.Runner.Sessions.Tests.Actions.Utils;
using CountPolicyConfig = QaaS.Framework.Policies.ConfigurationObjects.CountPolicyConfig;

namespace QaaS.Runner.Sessions.Tests.Actions;

[TestFixture]
public class PacketActionTests
{
    private readonly Mock<IChunkSender> _sender = new();
    private readonly Mock<IChunkReader> _reader = new();
    private readonly ConcurrentQueue<string> _events = new();
    private InternalContext _context = null!;

    private static DetailedData<object> Frame(int i) =>
        new()
        {
            Body = new byte[] { (byte)i },
            MetaData = new MetaData { Packet = new Packet { SequenceIndex = i } },
        };

    private static SessionBuilder Session() =>
        new SessionBuilder()
            .Named("test")
            .AtStage(0)
            .WithTimeoutBefore(0)
            .WithTimeoutAfter(0)
            .AddStage(new StageConfig(0, 0, 0));

    private static PublisherBuilder Publisher(int count = 5, int burstPauseMs = 1) =>
        new PublisherBuilder()
            .Named("tx")
            .AtStage(0)
            .AddDataSource("frames")
            .WithChunks(new Chunks { ChunkSize = 3 })
            .Configure(
                new PacketSenderConfig
                {
                    ReplayRatePacketsPerSecond = 50,
                    ReplayPacketCount = count,
                    BurstPauseMs = burstPauseMs,
                    CommandTimeoutSeconds = 2,
                }
            );

    private static ConsumerBuilder Consumer() =>
        new ConsumerBuilder()
            .Named("rx")
            .AtStage(0)
            .WithTimeout(3000)
            .Configure(
                new PacketReaderConfig { CapturePacketCount = 2, CommandTimeoutSeconds = 2 }
            );

    [SetUp]
    public void Setup()
    {
        _events.Clear();
        _reader.Reset();
        _sender.Reset();
        var generator = new Mock<IGenerator>();
        generator
            .Setup(g =>
                g.Generate(
                    It.IsAny<IImmutableList<SessionData>>(),
                    It.IsAny<IImmutableList<DataSource>>()
                )
            )
            .Returns(Enumerable.Range(0, 5).Select(i => (Data<object>)Frame(i)));
        var data = new DataSource
        {
            Name = "frames",
            Generator = generator.Object,
            Lazy = true,
        };
        _context = CreationalFunctions.CreateContext("test", [data]);
        _sender
            .Setup(s => s.SendChunk(It.IsAny<IEnumerable<Data<object>>>()))
            .Returns(
                (IEnumerable<Data<object>> items) =>
                {
                    var frames = items
                        .Select(item => new DetailedData<object>
                        {
                            Body = item.Body,
                            MetaData = item.MetaData,
                        })
                        .ToArray();
                    _events.Enqueue("send" + frames.Length);
                    return frames;
                }
            );
        _reader.Setup(r => r.Connect()).Callback(() => _events.Enqueue("ready"));
        _reader.Setup(r => r.ReadChunk(TimeSpan.FromSeconds(3))).Returns([Frame(0), Frame(1)]);
        _context.SetSessionActionOverrides(
            new SessionActionOverrides
            {
                Publisher = _ => (null, _sender.Object),
                Consumer = _ => (null, _reader.Object),
            }
        );
    }

    [TestCase(0)]
    [TestCase(1)]
    public void PublisherAlone_SendsSelectedFramesInOrder(int burstPauseMs)
    {
        var result = Session()
            .AddPublisher(Publisher(burstPauseMs: burstPauseMs))
            .Build(_context, [])
            .Run(_context.ExecutionData)!;
        Assert.That(result.SessionFailures, Is.Empty);
        Assert.That(_events, Is.EqualTo(new[] { "send3", "send2" }));
        Assert.That(
            result.Inputs!.Single().Data.Select(x => x.MetaData!.Packet!.SequenceIndex),
            Is.EqualTo(new long[] { 0, 1, 2, 3, 4 })
        );
        _sender.Verify(s => s.Disconnect(), Times.Once);
        _reader.Verify(r => r.Connect(), Times.Never);
    }

    [Test]
    public void Publisher_UsesNativeIterationAndChunkPolicyBoundaries()
    {
        var publisher = Publisher(10)
            .WithIterations(2)
            .AddPolicy(new PolicyBuilder().WithCount(new CountPolicyConfig { Count = 3 }));
        var result = Session()
            .AddPublisher(publisher)
            .Build(_context, [])
            .Run(_context.ExecutionData)!;
        Assert.That(result.SessionFailures, Is.Empty);
        Assert.That(_events, Is.EqualTo(new[] { "send3", "send2", "send3" }));
    }

    [Test]
    public void ConsumerAlone_ReturnsFramesAndMetadata()
    {
        var action = Consumer().Build(_context, [], "test");
        Assert.That(action, Is.TypeOf<ChunkConsumer>());
        var result = Session()
            .AddConsumer(Consumer())
            .Build(_context, [])
            .Run(_context.ExecutionData)!;
        Assert.That(result.SessionFailures, Is.Empty);
        var serialized = QaaS.Framework.SDK.Session.SessionDataSerialization.SerializeSessionData(
            result
        );
        var stored = QaaS.Framework.SDK.Session.SessionDataSerialization.DeserializeSessionData(
            serialized
        );
        var frames = stored.Outputs!.Single().Data;
        Assert.That(frames[0].Body, Is.EqualTo(new byte[] { 0 }));
        Assert.That(frames[1].MetaData!.Packet!.SequenceIndex, Is.EqualTo(1));
        _reader.Verify(r => r.Disconnect(), Times.Once);
        _sender.Verify(s => s.Connect(), Times.Never);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void IndependentlyBuiltActions_RunIndependentlyInEitherRegistrationOrder(
        bool publishFirst
    )
    {
        using var publisher = Publisher().Build(_context, [], "test")!;
        Assert.That(publisher, Is.TypeOf<ChunkPublisher>());
        publisher.InitializeIterableSerializableSaveIterator(
            _context.ExecutionData.SessionDatas,
            _context.ExecutionData.DataSources
        );
        using var consumer = Consumer().Build(_context, [], "test")!;
        if (publishFirst)
            publisher.ExportRunningCommunicationData(_context, "test");
        consumer.ExportRunningCommunicationData(_context, "test");
        if (!publishFirst)
            publisher.ExportRunningCommunicationData(_context, "test");

        _sender.Setup(s => s.Connect()).Throws(new IOException("unreachable"));

        Assert.Catch<IOException>(() => publisher.Act());
        Assert.DoesNotThrow(() => consumer.Act());
        _reader.Verify(r => r.Connect(), Times.Once);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void SameSession_AllowsMultipleIndependentPacketActions(bool duplicatePublisher)
    {
        var session = Session().AddPublisher(Publisher()).AddConsumer(Consumer());
        if (duplicatePublisher)
            session.AddPublisher(Publisher().Named("other-tx"));
        else
            session.AddConsumer(Consumer().Named("other-rx"));

        var result = session.Build(_context, []).Run(_context.ExecutionData)!;
        Assert.That(result.SessionFailures, Is.Empty);
        Assert.That(result.Inputs, Has.Count.EqualTo(duplicatePublisher ? 2 : 1));
        Assert.That(result.Outputs, Has.Count.EqualTo(duplicatePublisher ? 1 : 2));
    }

    [Test]
    public void SeparatelyRegisteredSessions_DoNotPairTheirPacketActions()
    {
        var other = CreationalFunctions.CreateContext("other", []);
        other.SetSessionActionOverrides(_context.GetSessionActionOverrides()!);
        using var publisher = Publisher().Build(_context, [], "test")!;
        Assert.That(publisher, Is.TypeOf<ChunkPublisher>());
        publisher.InitializeIterableSerializableSaveIterator(
            _context.ExecutionData.SessionDatas,
            _context.ExecutionData.DataSources
        );
        using var consumer = Consumer().Build(other, [], "other")!;
        publisher.ExportRunningCommunicationData(_context, "test");
        consumer.ExportRunningCommunicationData(other, "other");

        publisher.Act();
        consumer.Act();

        Assert.That(_events, Is.EqualTo(new[] { "send3", "send2", "ready" }));
    }

    [Test]
    public void PublisherAlone_UnrelatedConsumerBuildFailureDoesNotBlockReplay()
    {
        var result = Session()
            .AddPublisher(Publisher())
            .AddConsumer(new ConsumerBuilder().Named("unconfigured").WithTimeout(500))
            .Build(_context, [])
            .Run(_context.ExecutionData)!;

        Assert.That(result.SessionFailures.Single().Name, Is.EqualTo("unconfigured"));
        Assert.That(_events, Is.EqualTo(new[] { "send3", "send2" }));
    }

    [Test]
    public void ConsumerAlone_UnrelatedPublisherBuildFailureDoesNotBlockCapture()
    {
        var result = Session()
            .AddConsumer(Consumer())
            .AddPublisher(new PublisherBuilder().Named("unconfigured"))
            .Build(_context, [])
            .Run(_context.ExecutionData)!;

        Assert.That(result.SessionFailures.Single().Name, Is.EqualTo("unconfigured"));
        Assert.That(_events, Is.EqualTo(new[] { "ready" }));
    }

    [TestCase(3, 2, "sequential chunk sends")]
    [TestCase(null, 1, "positive Chunk.ChunkSize")]
    [TestCase(0, 1, "positive Chunk.ChunkSize")]
    [TestCase(-1, 1, "positive Chunk.ChunkSize")]
    public void SameSession_InvalidPublisherDoesNotPreventIndependentCapture(
        int? chunkSize,
        int workers,
        string error
    )
    {
        var result = Session()
            .AddPublisher(
                Publisher()
                    .WithChunks(new Chunks { ChunkSize = chunkSize })
                    .WithParallelism(workers)
            )
            .AddConsumer(Consumer())
            .Build(_context, [])
            .Run(_context.ExecutionData)!;

        Assert.That(
            result.SessionFailures.Select(failure => failure.Reason.Message),
            Has.Some.Contains(error)
        );
        _reader.Verify(r => r.Connect(), Times.Once);
        _sender.Verify(s => s.Connect(), Times.Never);
    }

    [Test]
    public void SameSession_PublisherConnectionFailureDoesNotPreventCapture()
    {
        _sender.Setup(s => s.Connect()).Throws(new IOException("unreachable"));
        var result = Session()
            .AddPublisher(Publisher())
            .AddConsumer(Consumer())
            .Build(_context, [])
            .Run(_context.ExecutionData)!;
        Assert.That(result.SessionFailures, Is.Not.Empty);
        _reader.Verify(r => r.Connect(), Times.Once);
        _sender.Verify(s => s.SendChunk(It.IsAny<IEnumerable<Data<object>>>()), Times.Never);
    }

    [Test]
    public void SameSession_FailedCaptureDoesNotPreventReplay()
    {
        _reader.Setup(r => r.Connect()).Throws(new IOException("invalid BPF"));
        var result = Session()
            .AddPublisher(Publisher())
            .AddConsumer(Consumer())
            .Build(_context, [])
            .Run(_context.ExecutionData)!;
        Assert.That(result.SessionFailures, Is.Not.Empty);
        _sender.Verify(s => s.SendChunk(It.IsAny<IEnumerable<Data<object>>>()), Times.Exactly(2));
    }

    [TestCase(0, false)]
    [TestCase(-1, false)]
    [TestCase(100, true)]
    public void DirectConsumer_InvalidSettingsFailBeforeReaderCreation(
        int timeout,
        bool deserialize
    )
    {
        var consumer = Consumer().WithTimeout(timeout);
        if (deserialize)
            consumer.WithDeserializer(
                new DeserializeConfig { Deserializer = SerializationType.Json }
            );
        var failures = new List<ActionFailure>();
        var requested = false;
        _context.SetSessionActionOverrides(
            new SessionActionOverrides
            {
                Consumer = _ =>
                {
                    requested = true;
                    return (null, _reader.Object);
                },
                Publisher = _ => (null, _sender.Object),
            }
        );
        using var action = consumer.Build(_context, failures, "test");
        Assert.That(action, Is.Null);
        Assert.That(failures, Has.Count.EqualTo(1));
        Assert.That(requested, Is.False);
        using var publisher = Publisher().Build(_context, failures, "test");
        Assert.That(publisher, Is.Not.Null);
    }

    [Test]
    public void ChunkPublisher_LogsOriginalsWithConfirmationTimestamps()
    {
        var when = DateTime.UnixEpoch.AddHours(1);
        _sender
            .Setup(s => s.SendChunk(It.IsAny<IEnumerable<Data<object>>>()))
            .Returns(
                (IEnumerable<Data<object>> items) =>
                    items.Select(_ => new DetailedData<object>
                    {
                        Body = new byte[] { 99 },
                        Timestamp = when,
                    })
            );
        var result = Session()
            .AddPublisher(Publisher())
            .Build(_context, [])
            .Run(_context.ExecutionData)!;
        Assert.That(result.SessionFailures, Is.Empty);
        var item = result.Inputs!.Single().Data.First();
        Assert.That(item.Body, Is.EqualTo(new byte[] { 0 }));
        Assert.That(item.MetaData!.Packet!.SequenceIndex, Is.Zero);
        Assert.That(item.Timestamp, Is.EqualTo(when));
    }

    [TestCase(0)]
    [TestCase(2)]
    [TestCase(4)]
    public void ChunkPublisher_RejectsIncompleteOrExtraReplies(int replies)
    {
        _sender
            .Setup(s => s.SendChunk(It.IsAny<IEnumerable<Data<object>>>()))
            .Returns(Enumerable.Range(0, replies).Select(Frame));
        var result = Session()
            .AddPublisher(Publisher())
            .Build(_context, [])
            .Run(_context.ExecutionData)!;
        Assert.That(result.SessionFailures, Has.Count.EqualTo(1));
    }

    [Test]
    public void ChunkPublisher_ByteSplitsPreserveOrder()
    {
        var builder = Publisher().WithChunks(new Chunks { ChunkSize = 3, MaxBytes = 2 });
        var result = Session()
            .AddPublisher(builder)
            .Build(_context, [])
            .Run(_context.ExecutionData)!;
        Assert.That(result.SessionFailures, Is.Empty);
        Assert.That(_events, Is.EqualTo(new[] { "send2", "send2", "send1" }));
    }

    [Test]
    public void Publisher_SerializerIsRejectedBeforeCreatingSender()
    {
        var failures = new List<ActionFailure>();
        var builder = Publisher()
            .WithSerializer(new SerializeConfig { Serializer = SerializationType.Json });
        var requested = false;
        _context.SetSessionActionOverrides(
            new SessionActionOverrides
            {
                Publisher = _ =>
                {
                    requested = true;
                    return (null, _sender.Object);
                },
            }
        );

        using var action = builder.Build(_context, failures, "test");

        Assert.That(action, Is.Null);
        Assert.That(failures.Single().Reason.Message, Does.Contain(nameof(builder.Serialize)));
        Assert.That(requested, Is.False);
    }
}
