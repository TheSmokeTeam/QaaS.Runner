using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using QaaS.Framework.Policies;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Hooks.Generator;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.CommunicationDataObjects;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Framework.Serialization;
using QaaS.Runner.Sessions.Actions.Consumers;
using QaaS.Runner.Sessions.Actions.Consumers.Builders;
using QaaS.Runner.Sessions.Actions.Publishers;
using QaaS.Runner.Sessions.Actions.Publishers.Builders;
using QaaS.Runner.Sessions.Actions.Transactions;
using QaaS.Runner.Sessions.Actions.Transactions.Builders;
using QaaS.Runner.Sessions.Extensions;
using QaaS.Runner.Sessions.Tests.Actions.Utils;
using SingleConsumer = QaaS.Runner.Sessions.Actions.Consumers.Consumer;
using SinglePublisher = QaaS.Runner.Sessions.Actions.Publishers.Publisher;

namespace QaaS.Runner.Sessions.Tests.Actions;

[TestFixture]
public class CaptureLimitTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    private static DataSource Source(int count)
    {
        var generator = new Mock<IGenerator>();
        generator
            .Setup(g =>
                g.Generate(
                    It.IsAny<IImmutableList<SessionData>>(),
                    It.IsAny<IImmutableList<DataSource>>()
                )
            )
            .Returns(() => Enumerable.Range(0, count).Select(i => new Data<object> { Body = i }));
        return new DataSource
        {
            Name = "rows",
            Lazy = true,
            DataSourceList = ImmutableList<DataSource>.Empty,
            Generator = generator.Object,
        };
    }

    private sealed class FixedClockCollector(IFetcher fetcher, ILogger log)
        : Sessions.Actions.Collectors.Collector("samples", fetcher, new DataFilter(), 0, 0, 0, log)
    {
        private int _calls;

        protected override DateTime GetCurrentUtcTime() =>
            _calls++ == 0 ? DateTime.UnixEpoch.AddTicks(-1) : DateTime.UnixEpoch;
    }

    [Test]
    public void Actions_LogCleanupWarningsAndNamedFailuresWithTheirReason()
    {
        var log = new ActionLog();
        var cleanup = new Mock<IDisposable>();
        var cause = new InvalidOperationException("Connection closed");
        cleanup.Setup(c => c.Dispose()).Throws(cause);

        new[] { cleanup.Object }.DisposeOfEnumerable("clients", log);
        new List<ActionFailure>().AppendActionFailure(
            cause,
            "checkout",
            log,
            "Publisher",
            "send",
            "Kafka"
        );

        Assert.That(log.Problems, Has.Count.EqualTo(2));
        var warning = log.Problems[0];
        Assert.That(warning.Level, Is.EqualTo(LogLevel.Warning));
        Assert.That(warning.Exception, Is.SameAs(cause));
        Assert.That(warning.Message, Does.Contain("clients"));
        var error = log.Problems[1];
        Assert.That(error.Level, Is.EqualTo(LogLevel.Error));
        Assert.That(
            error.Message,
            Does.Contain("checkout").And.Contain("Kafka send").And.Contain(cause.Message)
        );
    }

    [Test]
    public void Actions_LogProcessedAndCapturedCountsSeparatelyForAnEnabledLogger()
    {
        var messages = new ActionLog();
        var sender = new Mock<ISender>();
        sender
            .Setup(s => s.Send(It.IsAny<Data<object>>()))
            .Returns<Data<object>>(row => row.CloneDetailed());
        using var publisher = new SinglePublisher(
            "produce",
            sender.Object,
            0,
            new DataFilter(),
            null,
            false,
            null,
            2,
            0,
            null,
            [],
            ["rows"],
            messages
        )
        {
            CaptureLimit = 2,
        };
        publisher.InitializeIterableSerializableSaveIterator([], [Source(3)]);
        var published = publisher.Act();

        var reader = new Mock<IReader>();
        reader
            .SetupSequence(r => r.Read(It.IsAny<TimeSpan>()))
            .Returns(new DetailedData<object> { Body = "first" })
            .Returns(new DetailedData<object> { Body = "last" })
            .Returns((DetailedData<object>?)null);
        using var consumer = new SingleConsumer(
            "receive",
            reader.Object,
            Timeout,
            Timeout,
            0,
            null,
            new DataFilter(),
            null,
            null,
            messages
        )
        {
            CaptureLimit = 0,
        };
        var consumed = consumer.Act();

        var fetcher = new Mock<IFetcher>();
        fetcher.Setup(f => f.Collect(DateTime.UnixEpoch, DateTime.UnixEpoch)).Returns([]);
        using var collector = new FixedClockCollector(fetcher.Object, messages);
        collector.SetCollectionTimes(DateTime.UnixEpoch, DateTime.UnixEpoch);
        var collected = collector.Act();

        Assert.That(published.Input, Has.Count.EqualTo(2));
        Assert.That(consumed.Output, Is.Empty);
        Assert.That(collected.Output, Is.Empty);
        Assert.That(
            messages.Info,
            Does.Contain("Action produce processed 6 item(s) and captured 2. CaptureLimit=2")
        );
        Assert.That(
            messages.Info,
            Does.Contain("Action receive processed 2 item(s) and captured 0. CaptureLimit=0")
        );
        Assert.That(messages.Info.Any(m => m.StartsWith("Collector samples")), Is.True);
        Assert.That(messages.Debug, Does.Contain("Finished publisher produce. LoggedInputCount=2"));
        Assert.That(
            messages.Debug,
            Does.Contain("Finished consumer receive. CollectedOutputCount=0")
        );
        Assert.That(messages.Debug.Count(m => m.StartsWith("Current UTC time")), Is.EqualTo(1));
    }

    private static void CheckLive(object action, string field, int expected)
    {
        var running =
            (RunningCommunicationData<object>)
                action
                    .GetType()
                    .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(action)!;
        Assert.That(running.Data.IsAddingCompleted, Is.True);
        Assert.That(running.Data.Count, Is.EqualTo(expected));
        Assert.That(running.Queue.Count, Is.EqualTo(expected));
        Assert.That(running.GetData().Count(), Is.EqualTo(expected));
    }

    [Test]
    public void Publisher_LiveEnumerationAdvancesWithEachSendAndRemainsReplayable()
    {
        const int count = 64;
        var sender = new Mock<ISender>();
        using var publisher = new SinglePublisher(
            "events",
            sender.Object,
            0,
            new DataFilter { Body = true },
            null,
            false,
            null,
            1,
            0,
            null,
            [],
            ["rows"],
            NullLogger.Instance
        );
        publisher.InitializeIterableSerializableSaveIterator([], [Source(count)]);
        var live =
            (RunningCommunicationData<object>)
                typeof(BasePublisher)
                    .GetField(
                        "RunningCommunicationData",
                        BindingFlags.Instance | BindingFlags.NonPublic
                    )!
                    .GetValue(publisher)!;
        live.DataCancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(5));
        using var read = live.GetData().GetEnumerator();
        sender
            .Setup(client => client.Send(It.IsAny<Data<object>>()))
            .Returns<Data<object>>(row =>
            {
                var id = (int)row.Body!;
                if (id > 0)
                {
                    Assert.That(read.MoveNext(), Is.True);
                    Assert.That(read.Current.Body, Is.EqualTo(id - 1));
                }
                return row.CloneDetailed();
            });

        var stored = publisher.Act();
        Assert.That(read.MoveNext(), Is.True);
        Assert.That(read.Current.Body, Is.EqualTo(count - 1));
        Assert.That(read.MoveNext(), Is.False);
        Assert.That(live.GetData(), Is.EqualTo(stored.Input));
        Assert.That(live.Queue, Is.EqualTo(stored.Input));
        Assert.That(live.Data.IsCompleted, Is.True);
    }

    [TestCase(null)]
    [TestCase(0)]
    [TestCase(3)]
    [TestCase(1000)]
    public void Builders_RetainLimitsAcrossClones_AndDefaultToFullCapture(int? limit)
    {
        var pub = new PublisherBuilder();
        var read = new ConsumerBuilder();
        var tx = new TransactionBuilder();
        Assert.That(new[] { pub.CaptureLimit, read.CaptureLimit, tx.CaptureLimit }, Is.All.Null);
        Assert.That(pub.WithCaptureLimit(limit).Clone().CaptureLimit, Is.EqualTo(limit));
        Assert.That(read.WithCaptureLimit(limit).Clone().CaptureLimit, Is.EqualTo(limit));
        Assert.That(tx.WithCaptureLimit(limit).Clone().CaptureLimit, Is.EqualTo(limit));
        Assert.Throws<ArgumentOutOfRangeException>(() => pub.WithCaptureLimit(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => read.WithCaptureLimit(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => tx.WithCaptureLimit(-1));
    }

    [TestCase(null, 1)]
    [TestCase(0, 1)]
    [TestCase(0, 8)]
    [TestCase(13, 1)]
    [TestCase(13, 8)]
    [TestCase(400, 8)]
    public void Publisher_LimitIsSharedByAllIterationsAndWorkers_WithoutChangingSendCount(
        int? limit,
        int chunkSize
    )
    {
        var sent = 0;
        var sender = new Mock<ISender>();
        var chunk = new Mock<IChunkSender>();
        DetailedData<object> Accept(Data<object> row)
        {
            Interlocked.Increment(ref sent);
            return row.CloneDetailed();
        }

        sender.Setup(s => s.Send(It.IsAny<Data<object>>())).Returns<Data<object>>(Accept);
        chunk
            .Setup(s => s.SendChunk(It.IsAny<IEnumerable<Data<object>>>()))
            .Returns<IEnumerable<Data<object>>>(items => items.Select(Accept));
        using BasePublisher pub =
            chunkSize == 1
                ? new SinglePublisher(
                    "pub",
                    sender.Object,
                    0,
                    new DataFilter(),
                    null,
                    false,
                    4,
                    3,
                    0,
                    null,
                    [],
                    ["rows"],
                    NullLogger.Instance
                )
                {
                    CaptureLimit = limit,
                }
                : new ChunkPublisher(
                    "pub",
                    chunk.Object,
                    0,
                    new DataFilter(),
                    null,
                    4,
                    chunkSize,
                    false,
                    3,
                    0,
                    null,
                    [],
                    ["rows"],
                    NullLogger.Instance
                )
                {
                    CaptureLimit = limit,
                };
        pub.InitializeIterableSerializableSaveIterator([], [Source(117)]);

        var data = pub.Act();
        Assert.That(sent, Is.EqualTo(351));
        var captured = Math.Min(limit ?? sent, sent);
        Assert.That(data.Input, Has.Count.EqualTo(captured));
        CheckLive(pub, "RunningCommunicationData", captured);
        if (chunkSize == 1)
            sender.Verify(s => s.Disconnect(), Times.Once);
        else
            chunk.Verify(s => s.Disconnect(), Times.Once);
    }

    [TestCase(false, null)]
    [TestCase(true, 0)]
    [TestCase(false, 0)]
    [TestCase(true, 5)]
    [TestCase(false, 5)]
    [TestCase(true, 100)]
    public void Consumer_CountPolicyStillCountsAllReads(bool useChunk, int? limit)
    {
        var reads = 0;
        IEnumerable<DetailedData<object>> Items()
        {
            while (reads < 100)
                yield return new DetailedData<object> { Body = ++reads };
        }

        var reader = new Mock<IReader>();
        reader.Setup(r => r.Read(It.IsAny<TimeSpan>())).Returns(() => Items().FirstOrDefault());
        var chunk = new Mock<IChunkReader>();
        chunk.Setup(r => r.ReadChunk(It.IsAny<TimeSpan>())).Returns(Items);
        var stop = new CountPolicy(29);
        using BaseConsumer consume = useChunk
            ? new ChunkConsumer(
                "read",
                chunk.Object,
                Timeout,
                Timeout,
                0,
                stop,
                new DataFilter(),
                null,
                null,
                NullLogger.Instance
            )
            {
                CaptureLimit = limit,
            }
            : new SingleConsumer(
                "read",
                reader.Object,
                Timeout,
                Timeout,
                0,
                stop,
                new DataFilter(),
                null,
                null,
                NullLogger.Instance
            )
            {
                CaptureLimit = limit,
            };

        var result = consume.Act();
        Assert.That(reads, Is.EqualTo(29));
        var captured = Math.Min(limit ?? reads, reads);
        Assert.That(
            result.Output!.Select(row => row!.Body),
            Is.EqualTo(Enumerable.Range(1, captured))
        );
        CheckLive(consume, "RunningCommunicationData", captured);
    }

    [Test]
    public void Consumer_GapBeforeCountLimit_FinishesWithOnlyTheReceivedPrefix()
    {
        var reader = new Mock<IReader>();
        var first = TimeSpan.FromSeconds(30);
        var idle = TimeSpan.FromSeconds(5);
        reader.Setup(r => r.Read(first)).Returns(new DetailedData<object> { Body = 0 });
        reader
            .SetupSequence(r => r.Read(idle))
            .Returns(new DetailedData<object> { Body = 1 })
            .Returns((DetailedData<object>?)null)
            .Returns(new DetailedData<object> { Body = 2 });
        using var consumer = new SingleConsumer(
            "read",
            reader.Object,
            idle,
            first,
            0,
            new CountPolicy(3),
            new DataFilter(),
            null,
            null,
            NullLogger.Instance
        );

        var result = consumer.Act();

        Assert.That(result.Output!.Select(row => row!.Body), Is.EqualTo(new[] { 0, 1 }));
        CheckLive(consumer, "RunningCommunicationData", 2);
        reader.Verify(r => r.Read(first), Times.Once);
        reader.Verify(r => r.Read(idle), Times.Exactly(2));
        reader.Verify(r => r.Disconnect(), Times.Once);
    }

    [TestCase(null, false)]
    [TestCase(0, false)]
    [TestCase(13, false)]
    [TestCase(0, true)]
    [TestCase(13, true)]
    [TestCase(500, true)]
    public void Transaction_RetainsMatchedPairsAcrossParallelCompletions(int? limit, bool stream)
    {
        var protocol = new Mock<ITransactor>();
        protocol
            .Setup(t => t.Transact(It.IsAny<Data<object>>()))
            .Returns<Data<object>>(row => new Tuple<DetailedData<object>, DetailedData<object>?>(
                row.CloneDetailed(),
                row.CloneDetailed()
            ));
        using var action = new Transaction(
            "tx",
            protocol.Object,
            0,
            new DataFilter(),
            new DataFilter(),
            null,
            false,
            8,
            1,
            0,
            null,
            null,
            null,
            [],
            ["rows"],
            NullLogger.Instance
        )
        {
            CaptureLimit = limit,
            StreamInputs = stream,
        };
        action.InitializeIterableSerializableSaveIterator([], [Source(401)]);

        var result = action.Act();
        protocol.Verify(t => t.Transact(It.IsAny<Data<object>>()), Times.Exactly(401));
        var captured = Math.Min(limit ?? 401, 401);
        Assert.That(result.Input, Has.Count.EqualTo(captured));
        var inputs = result.Input!.ToDictionary(x => x.MetaData!.IoMatchIndex!.Value, x => x.Body);
        Assert.That(
            result.Output!.ToDictionary(x => x!.MetaData!.IoMatchIndex!.Value, x => x!.Body),
            Is.EqualTo(inputs)
        );
        CheckLive(action, "_receivedRunningCommunicationData", captured);
        CheckLive(action, "_sentRunningCommunicationData", captured);
    }

    [Test]
    public void Transaction_UncapturedMalformedReply_StillFails()
    {
        var protocol = new Mock<ITransactor>();
        protocol
            .Setup(t => t.Transact(It.IsAny<Data<object>>()))
            .Returns<Data<object>>(row => new Tuple<DetailedData<object>, DetailedData<object>?>(
                row.CloneDetailed(),
                new DetailedData<object> { Body = "bad"u8.ToArray() }
            ));
        using var action = new Transaction(
            "tx",
            protocol.Object,
            0,
            new DataFilter(),
            new DataFilter(),
            null,
            false,
            null,
            1,
            0,
            null,
            SerializationType.Json,
            typeof(int),
            [],
            ["rows"],
            NullLogger.Instance
        )
        {
            CaptureLimit = 0,
        };
        action.InitializeIterableSerializableSaveIterator([], [Source(2)]);
        Assert.Catch<JsonException>(() => action.Act());
    }

    [Test]
    public void Consumer_UncapturedInvalidData_StillFails()
    {
        var reader = new Mock<IReader>();
        reader.Setup(r => r.Read(Timeout)).Returns(new DetailedData<object> { Body = 7 });
        using var consume = new SingleConsumer(
            "read",
            reader.Object,
            Timeout,
            null,
            0,
            new CountPolicy(1),
            new DataFilter(),
            SerializationType.Json,
            typeof(int),
            NullLogger.Instance
        )
        {
            CaptureLimit = 0,
        };
        Assert.Throws<InvalidCastException>(() => consume.Act());
    }
}
