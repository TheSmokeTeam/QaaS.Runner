using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using QaaS.Framework.Protocols.ConfigurationObjects.RabbitMq;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Hooks.Generator;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.SDK.Session.MetaDataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Framework.Serialization;
using QaaS.Runner.Sessions.Actions.Publishers;
using QaaS.Runner.Sessions.Extensions;
using SinglePublisher = QaaS.Runner.Sessions.Actions.Publishers.Publisher;

namespace QaaS.Runner.Sessions.Tests.Actions.Publisher;

[TestFixture]
public class PublishingContractTests
{
    private static readonly DateTime Epoch = new(2025, 5, 1, 0, 0, 0, DateTimeKind.Utc);

    private static DataSource Source(Func<IEnumerable<Data<object>>> generate)
    {
        var generator = new Mock<IGenerator>();
        generator
            .Setup(g =>
                g.Generate(
                    It.IsAny<IImmutableList<SessionData>>(),
                    It.IsAny<IImmutableList<DataSource>>()
                )
            )
            .Returns(generate);
        return new DataSource
        {
            Name = "source",
            Lazy = true,
            Generator = generator.Object,
            DataSourceList = ImmutableList<DataSource>.Empty,
        };
    }

    private static DetailedData<object> Acknowledge(Data<object> item) =>
        new()
        {
            Body = "server",
            Timestamp = Epoch.AddTicks(item.MetaData!.IoMatchIndex!.Value),
            MetaData = new MetaData(),
        };

    [Test]
    public void IterateWithOriginal_RepeatedAndPartialEnumerations_PreservePublicHistory()
    {
        Data<object>[] rows = [new() { Body = "a" }, new() { Body = "b" }];
        var iterator = new IterableSerializableDataIterator(rows, null);
        Assert.That(iterator.IterateWithOriginal().First().Original, Is.SameAs(rows[0]));
        Assert.That(iterator.IterateEnumerable(), Is.EqualTo(rows));
        Assert.That(iterator.IteratedData, Is.EqualTo(new[] { rows[0], rows[0], rows[1] }));
        Assert.That(iterator.GetDataBeforeSerialization(5), Is.SameAs(rows[1]));
    }

    [TestCase(false, null)]
    [TestCase(true, null)]
    [TestCase(false, 4)]
    [TestCase(true, 4)]
    public void Publish_MultipleIterationsAndPartialChunks_KeepOriginalAndMatchingAcknowledgement(
        bool chunks,
        int? parallel
    )
    {
        var count = 0;
        var source = Source(() =>
            Enumerable
                .Range(0, 17)
                .Select(_ =>
                {
                    var id = Interlocked.Increment(ref count);
                    return new Data<object>
                    {
                        Body = $"item-{id}",
                        MetaData = new MetaData { IoMatchIndex = id },
                    };
                })
        );
        var sender = new Mock<ISender>();
        var chunkSender = new Mock<IChunkSender>();
        sender.Setup(x => x.Send(It.IsAny<Data<object>>())).Returns<Data<object>>(Acknowledge);
        chunkSender
            .Setup(x => x.SendChunk(It.IsAny<IEnumerable<Data<object>>>()))
            .Returns<IEnumerable<Data<object>>>(rows => rows.Select(Acknowledge));
        var filter = new DataFilter
        {
            Body = true,
            MetaData = true,
            Timestamp = true,
        };
        using BasePublisher publisher = chunks
            ? new ChunkPublisher(
                "pub",
                chunkSender.Object,
                0,
                filter,
                null,
                parallel,
                4,
                false,
                2,
                0,
                SerializationType.Json,
                [],
                ["source"],
                NullLogger.Instance
            )
            : new SinglePublisher(
                "pub",
                sender.Object,
                0,
                filter,
                null,
                false,
                parallel,
                2,
                0,
                SerializationType.Json,
                [],
                ["source"],
                NullLogger.Instance
            );
        publisher.InitializeIterableSerializableSaveIterator([], [source]);
        var inputs = publisher.Act().Input!;
        Assert.That(count, Is.EqualTo(34));
        var ids = inputs.Select(i => i!.MetaData!.IoMatchIndex).ToList();
        Assert.That(ids, Is.EquivalentTo(Enumerable.Range(1, 34)));
        if (parallel == null)
            Assert.That(ids, Is.Ordered);
        foreach (var item in inputs)
        {
            var id = item!.MetaData!.IoMatchIndex!.Value;
            Assert.That(item.Body, Is.EqualTo($"item-{id}"));
            Assert.That(item.Timestamp, Is.EqualTo(Epoch.AddTicks(id)));
        }
    }

    [TestCase(true, true, true)]
    [TestCase(false, false, false)]
    [TestCase(false, true, false)]
    [TestCase(true, false, true)]
    public void Publish_NullTimestamp_FiltersOnceAndKeepsOriginalReferences(
        bool body,
        bool timestamp,
        bool metadata
    )
    {
        var original = new Data<object> { Body = new object(), MetaData = new MetaData() };
        var sender = new Mock<ISender>();
        sender.Setup(x => x.Send(original)).Returns(new DetailedData<object>());
        var filter = new DataFilter
        {
            Body = body,
            Timestamp = timestamp,
            MetaData = metadata,
        };
        using var publisher = new SinglePublisher(
            "pub",
            sender.Object,
            0,
            filter,
            null,
            false,
            null,
            1,
            0,
            null,
            [],
            ["source"],
            NullLogger.Instance
        );
        publisher.InitializeIterableSerializableSaveIterator([], [Source(() => [original])]);
        var before = DateTime.UtcNow;
        var result = publisher.Act().Input!.Single()!;
        Assert.That(result.Body, body ? Is.SameAs(original.Body) : Is.Null);
        Assert.That(result.MetaData, metadata ? Is.SameAs(original.MetaData) : Is.Null);
        if (timestamp)
            Assert.That(result.Timestamp, Is.InRange(before, DateTime.UtcNow));
        else
            Assert.That(result.Timestamp, Is.Null);
    }

    [Test]
    public void Publish_ReusesOnlyCompleteIndependentReceiptsMatchingTheOriginal(
        [Values] bool chunk,
        [Values] bool owned,
        [Values] bool serialize,
        [Values] bool keepBody
    )
    {
        var original = new Data<object>
        {
            Body = "first",
            MetaData = new MetaData { IoMatchIndex = 1 },
        };
        var receipt = original.CloneDetailed(Epoch);
        DetailedData<object> AcknowledgeRow(Data<object> row) => receipt = row.CloneDetailed(Epoch);
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<Data<object>>())).Returns<Data<object>>(AcknowledgeRow);
        var batch = new Mock<IChunkSender>();
        batch
            .Setup(s => s.SendChunk(It.IsAny<IEnumerable<Data<object>>>()))
            .Returns<IEnumerable<Data<object>>>(rows => rows.Select(AcknowledgeRow).ToArray());

        // Exercise the same ownership and logging decisions as the builders without a network.
        var log = NullLogger.Instance;
        var protocol = owned
            ? new RabbitMqProtocol(
                new RabbitMqSenderConfig
                {
                    Host = "127.0.0.1",
                    QueueName = "test",
                    PublisherConfirms = true,
                },
                log
            )
            : null;
        var filter = new DataFilter { Body = keepBody };
        SerializationType? codec = serialize ? SerializationType.Json : null;
        using BasePublisher publisher = chunk
            ? new ChunkPublisher(
                "test",
                batch.Object,
                0,
                filter,
                null,
                null,
                4,
                false,
                1,
                0,
                codec,
                [],
                ["source"],
                log
            )
            {
                OwnedProtocol = protocol,
            }
            : new SinglePublisher(
                "test",
                sender.Object,
                0,
                filter,
                null,
                false,
                null,
                1,
                0,
                codec,
                [],
                ["source"],
                log
            )
            {
                OwnedProtocol = protocol,
            };
        publisher.InitializeIterableSerializableSaveIterator([], [Source(() => [original])]);
        var result = publisher.Act().Input!.Single();

        Assert.That(ReferenceEquals(receipt, result), Is.EqualTo(owned && keepBody && !serialize));
        Assert.That(result.Body, Is.SameAs(keepBody ? original.Body : null));
        Assert.That(result.MetaData, Is.SameAs(original.MetaData));
        Assert.That(result.Timestamp, Is.EqualTo(Epoch));
        Assert.That(receipt.Body, serialize ? Is.TypeOf<byte[]>() : Is.SameAs(original.Body));
    }

    [Test]
    public void ChunkPublisher_MismatchedResponseCount_RejectsChunkBeforeLogging()
    {
        var sender = new Mock<IChunkSender>();
        sender
            .Setup(x => x.SendChunk(It.IsAny<IEnumerable<Data<object>>>()))
            .Returns(Array.Empty<DetailedData<object>>());
        using var pub = new ChunkPublisher(
            "pub",
            sender.Object,
            0,
            new DataFilter(),
            null,
            null,
            4,
            false,
            1,
            0,
            null,
            [],
            ["source"],
            NullLogger.Instance
        );
        pub.InitializeIterableSerializableSaveIterator([], [Source(() => [new Data<object>()])]);
        var error = Assert.Throws<InvalidOperationException>(() => pub.Act());
        Assert.That(
            error!.Message,
            Is.EqualTo("Chunk publisher pub sent 1 items but received 0 responses.")
        );
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(4)]
    public void ApplyToAll_BoundedScheduling_VisitsEachItemExactlyOnce(int parallelism)
    {
        var items = new int[97];
        var iterator = new IterableSerializableDataIterator(null, null);
        var active = 0;
        var overLimit = 0;
        iterator.ApplyToAll(
            Enumerable.Range(0, items.Length),
            i =>
            {
                if (Interlocked.Increment(ref active) > parallelism)
                    Interlocked.Increment(ref overLimit);
                Thread.Yield();
                Interlocked.Increment(ref items[i]);
                Interlocked.Decrement(ref active);
            },
            parallel: true,
            maxDegreeOfParallelism: parallelism
        );

        Assert.That(items, Is.All.EqualTo(1));
        Assert.That(overLimit, Is.Zero);
    }
}
