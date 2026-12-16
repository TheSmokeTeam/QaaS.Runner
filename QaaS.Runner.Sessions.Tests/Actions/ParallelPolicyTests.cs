using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using QaaS.Framework.Policies;
using QaaS.Framework.Policies.Exceptions;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Hooks.Generator;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Runner.Sessions.Actions.Publishers;
using QaaS.Runner.Sessions.Actions.Transactions;
using QaaS.Runner.Sessions.Extensions;
using SinglePublisher = QaaS.Runner.Sessions.Actions.Publishers.Publisher;

namespace QaaS.Runner.Sessions.Tests.Actions;

[TestFixture]
public class ParallelPolicyTests
{
    private static DataSource Source(Func<IEnumerable<Data<object>>> callback)
    {
        var generator = new Mock<IGenerator>();
        generator
            .Setup(g =>
                g.Generate(
                    It.IsAny<IImmutableList<SessionData>>(),
                    It.IsAny<IImmutableList<DataSource>>()
                )
            )
            .Returns(callback);
        return new DataSource
        {
            Name = "rows",
            Lazy = true,
            DataSourceList = ImmutableList<DataSource>.Empty,
            Generator = generator.Object,
        };
    }

    [TestCase(0, "maxCount")]
    [TestCase(-1, "initialCount")]
    public void Transaction_NonPositiveParallelism_StillFailsOnConstruction(
        int workers,
        string parameter
    )
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            using var tx = new Transaction(
                "orders",
                Mock.Of<ITransactor>(),
                0,
                new DataFilter(),
                new DataFilter(),
                null,
                false,
                workers,
                1,
                0,
                null,
                null,
                null,
                [],
                ["rows"],
                NullLogger.Instance
            );
        });
        Assert.That(error!.ParamName, Is.EqualTo(parameter));
    }

    [TestCase(null)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(8)]
    public void Actions_MultipleIterations_NeverExceedConfiguredConcurrency(int? workers)
    {
        const int count = 127;
        var active = 0;
        var calls = 0;
        DetailedData<object> Send(Data<object> row)
        {
            if (Interlocked.Increment(ref active) > (workers ?? 1))
                throw new InvalidOperationException("Exceeded configured parallelism.");
            Interlocked.Increment(ref calls);
            Thread.SpinWait(500);
            Interlocked.Decrement(ref active);
            return row.CloneDetailed();
        }

        var single = new Mock<ISender>();
        single.Setup(s => s.Send(It.IsAny<Data<object>>())).Returns<Data<object>>(Send);
        var chunk = new Mock<IChunkSender>();
        chunk
            .Setup(s => s.SendChunk(It.IsAny<IEnumerable<Data<object>>>()))
            .Returns<IEnumerable<Data<object>>>(rows => rows.Select(Send));
        var transactor = new Mock<ITransactor>();
        transactor
            .Setup(t => t.Transact(It.IsAny<Data<object>>()))
            .Returns<Data<object>>(row => new Tuple<DetailedData<object>, DetailedData<object>?>(
                Send(row),
                null
            ));
        var source = Source(() =>
            Enumerable.Range(0, count).Select(i => new Data<object> { Body = i })
        );

        using var pub = new SinglePublisher(
            "single",
            single.Object,
            0,
            new DataFilter(),
            null,
            false,
            workers,
            2,
            0,
            null,
            [],
            ["rows"],
            NullLogger.Instance
        );
        using var chunks = new ChunkPublisher(
            "chunks",
            chunk.Object,
            0,
            new DataFilter(),
            null,
            workers,
            8,
            false,
            2,
            0,
            null,
            [],
            ["rows"],
            NullLogger.Instance
        );
        using var tx = new Transaction(
            "tx",
            transactor.Object,
            0,
            new DataFilter(),
            new DataFilter(),
            null,
            false,
            workers,
            2,
            0,
            null,
            null,
            null,
            [],
            ["rows"],
            NullLogger.Instance
        );
        pub.InitializeIterableSerializableSaveIterator([], [source]);
        chunks.InitializeIterableSerializableSaveIterator([], [source]);
        tx.InitializeIterableSerializableSaveIterator([], [source]);

        foreach (var result in new[] { pub.Act(), chunks.Act(), tx.Act() })
            Assert.That(
                result.Input!.Select(row => row.Body),
                Is.EquivalentTo(Enumerable.Range(0, count).Concat(Enumerable.Range(0, count)))
            );
        Assert.That(active, Is.Zero);
        Assert.That(calls, Is.EqualTo(6 * count));
    }

    [TestCase(1, 1)]
    [TestCase(1, 7)]
    [TestCase(4, 1)]
    [TestCase(4, 7)]
    public void ParallelPublisher_CountStop_CompletesAndDisconnects(int workers, int chunkSize)
    {
        var calls = 0;
        var issued = 0;
        var single = new Mock<ISender>();
        var chunk = new Mock<IChunkSender>();
        single
            .Setup(s => s.Send(It.IsAny<Data<object>>()))
            .Returns<Data<object>>(row =>
            {
                Interlocked.Increment(ref calls);
                return row.CloneDetailed();
            });
        chunk
            .Setup(s => s.SendChunk(It.IsAny<IEnumerable<Data<object>>>()))
            .Returns<IEnumerable<Data<object>>>(rows =>
            {
                Interlocked.Increment(ref calls);
                return rows.Select(row => row.CloneDetailed());
            });
        using BasePublisher pub =
            chunkSize == 1
                ? new SinglePublisher(
                    "pub",
                    single.Object,
                    0,
                    new DataFilter(),
                    new CountPolicy(33),
                    true,
                    workers,
                    1,
                    0,
                    null,
                    [],
                    ["rows"],
                    NullLogger.Instance
                )
                : new ChunkPublisher(
                    "pub",
                    chunk.Object,
                    0,
                    new DataFilter(),
                    new CountPolicy(33),
                    workers,
                    chunkSize,
                    true,
                    1,
                    0,
                    null,
                    [],
                    ["rows"],
                    NullLogger.Instance
                );
        var source = Source(() =>
            Enumerable
                .Range(0, 10_000)
                .Select(_ => new Data<object> { Body = Interlocked.Increment(ref issued) })
        );
        pub.InitializeIterableSerializableSaveIterator([], [source]);

        var result = pub.Act();
        Assert.That(calls, Is.InRange(33, 33 + workers - 1));
        Assert.That(result.Input, Has.Count.EqualTo(calls * chunkSize));
        if (workers == 1)
            Assert.That(issued, Is.EqualTo(calls * chunkSize));
        if (chunkSize == 1)
            single.Verify(s => s.Disconnect(), Times.Once);
        else
            chunk.Verify(s => s.Disconnect(), Times.Once);
    }

    [TestCase(1)]
    [TestCase(4)]
    public void ParallelTransaction_CountStop_KeepsMatchingAcknowledgedInputAndOutput(int workers)
    {
        var protocol = new Mock<ITransactor>();
        protocol
            .Setup(t => t.Transact(It.IsAny<Data<object>>()))
            .Returns<Data<object>>(d => new Tuple<DetailedData<object>, DetailedData<object>?>(
                d.CloneDetailed(),
                d.CloneDetailed()
            ));
        using var tx = new Transaction(
            "tx",
            protocol.Object,
            0,
            new DataFilter(),
            new DataFilter(),
            new CountPolicy(10),
            false,
            workers,
            3,
            0,
            null,
            null,
            null,
            [],
            ["rows"],
            NullLogger.Instance
        );
        tx.InitializeIterableSerializableSaveIterator(
            [],
            [Source(() => Enumerable.Range(0, 64).Select(i => new Data<object> { Body = i }))]
        );
        var result = tx.Act();
        Assert.That(result.Input!.Count, Is.InRange(10, 10 + workers - 1));
        Assert.That(
            result.Input.Select(x => x.Body),
            Is.EquivalentTo(result.Output!.Select(x => x!.Body))
        );
    }

    [Test]
    public void ConcurrentFailure_WithPolicyAndProtocolErrors_PreservesTransportException()
    {
        using var callbacks = new Barrier(2);
        var protocol = new Mock<ISender>();
        protocol
            .Setup(s => s.Send(It.IsAny<Data<object>>()))
            .Returns<Data<object>>(row =>
            {
                if (!callbacks.SignalAndWait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Two workers did not start.");
                if ((int)row.Body! == 1)
                    throw new IOException("transport failed");
                return row.CloneDetailed();
            });
        using var pub = new SinglePublisher(
            "pub",
            protocol.Object,
            0,
            new DataFilter(),
            new CountPolicy(1),
            false,
            2,
            1,
            0,
            null,
            [],
            ["rows"],
            NullLogger.Instance
        );
        pub.InitializeIterableSerializableSaveIterator(
            [],
            [Source(() => [new Data<object> { Body = 1 }, new Data<object> { Body = 2 }])]
        );
        var failure = Assert.Throws<AggregateException>(() => pub.Act());
        Assert.That(
            failure!.Flatten().InnerExceptions.OfType<IOException>().Single().Message,
            Is.EqualTo("transport failed")
        );
    }
}
