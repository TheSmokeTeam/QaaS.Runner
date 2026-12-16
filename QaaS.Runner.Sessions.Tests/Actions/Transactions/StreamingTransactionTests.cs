using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using QaaS.Framework.Policies;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Hooks.Generator;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Framework.Serialization;
using QaaS.Runner.Sessions.Actions.Transactions;
using QaaS.Runner.Sessions.Actions.Transactions.Builders;
using QaaS.Runner.Sessions.Extensions;

namespace QaaS.Runner.Sessions.Tests.Actions.Transactions;

[TestFixture]
public class StreamingTransactionTests
{
    private static Transaction Create(
        Func<IEnumerable<Data<object>>> items,
        bool stream,
        int? workers = null,
        int iterations = 1,
        Policy? policy = null,
        Action? request = null,
        int? captureLimit = null
    )
    {
        var generator = new Mock<IGenerator>();
        generator
            .Setup(g =>
                g.Generate(
                    It.IsAny<IImmutableList<SessionData>>(),
                    It.IsAny<IImmutableList<DataSource>>()
                )
            )
            .Returns(items);
        var protocol = new Mock<ITransactor>();
        protocol
            .Setup(t => t.Transact(It.IsAny<Data<object>>()))
            .Returns<Data<object>>(data =>
            {
                request?.Invoke();
                var bytes = (byte[])data.Body!;
                return new Tuple<DetailedData<object>, DetailedData<object>?>(
                    data.CloneDetailed(),
                    new DetailedData<object> { Body = JsonSerializer.Deserialize<int>(bytes) }
                );
            });
        var transaction = new Transaction(
            "T",
            protocol.Object,
            2,
            new DataFilter(),
            new DataFilter(),
            policy,
            false,
            workers,
            iterations,
            0,
            SerializationType.Json,
            null,
            null,
            [],
            ["orders"],
            NullLogger.Instance
        )
        {
            StreamInputs = stream,
            CaptureLimit = captureLimit,
        };
        transaction.InitializeIterableSerializableSaveIterator(
            [],
            [
                new DataSource
                {
                    Name = "orders",
                    Lazy = true,
                    DataSourceList = ImmutableList<DataSource>.Empty,
                    Generator = generator.Object,
                },
            ]
        );
        return transaction;
    }

    private static IList<Data<object>> Retained(Transaction transaction)
    {
        var field = typeof(Transaction).GetField(
            "_iterableSerializableSaveIterator",
            BindingFlags.NonPublic | BindingFlags.Instance
        )!;
        return ((IterableSerializableDataIterator)field.GetValue(transaction)!).IteratedData;
    }

    [Test]
    public void Builder_DoesNotStreamParallelTransactionsUnlessRequested()
    {
        var builder = new TransactionBuilder().WithParallelism(4);
        Assert.That(builder.StreamInputs, Is.False);
        var copy = builder.WithStreamingInputs().Clone();
        builder.WithStreamingInputs(false);
        Assert.That(copy.StreamInputs, Is.True);
        Assert.That(builder.StreamInputs, Is.False);
    }

    [TestCase(null, false)]
    [TestCase(4, false)]
    [TestCase(null, true)]
    [TestCase(4, true)]
    public void SingleIteration_RetainsPairsWithoutASecondHistory(int? workers, bool stream)
    {
        using var transaction = Create(
            () => Enumerable.Range(0, 405).Select(i => new Data<object> { Body = i }),
            stream,
            workers
        );
        var result = transaction.Act();
        var actual = result
            .Input!.OrderBy(x => x.MetaData!.IoMatchIndex)
            .Select(x => x.Body)
            .ToArray();
        var paired = result
            .Output!.OrderBy(x => x!.MetaData!.IoMatchIndex)
            .Select(x => x!.Body)
            .ToArray();
        Assert.That(actual, Is.EqualTo(Enumerable.Range(0, 405)));
        Assert.That(paired, Is.EqualTo(actual));
        Assert.That(Retained(transaction), Is.Empty);
    }

    [TestCase(null)]
    [TestCase(1)]
    [TestCase(4)]
    public void Streaming_CountStop_ReadsOnlyInFlightRows(int? workers)
    {
        var read = 0;
        using var transaction = Create(
            () =>
                Enumerable
                    .Range(0, 8000)
                    .Select(_ => new Data<object> { Body = Interlocked.Increment(ref read) }),
            true,
            workers,
            2,
            new CountPolicy(10)
        );
        var result = transaction.Act();
        Assert.That(result.Input, Has.Count.InRange(10, 9 + (workers ?? 1)));
        Assert.That(read, Is.InRange(10, 9 + (workers ?? 1)));
        Assert.That(
            result.Output!.Select(x => x!.Body),
            Is.EquivalentTo(result.Input!.Select(x => x.Body))
        );
        Assert.That(Retained(transaction), Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Parallel_LateGeneratorError_OnlySendsEarlierRowsWhenStreaming(bool stream)
    {
        static IEnumerable<Data<object>> FailingSource()
        {
            yield return new Data<object> { Body = 15 };
            throw new InvalidDataException("bad input");
        }

        var sent = 0;
        using var transaction = Create(FailingSource, stream, 1, request: () => sent++);
        if (stream)
        {
            var error = Assert.Throws<AggregateException>(() => transaction.Act());
            Assert.That(
                error!.Flatten().InnerExceptions.Single(),
                Is.TypeOf<InvalidDataException>()
            );
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => transaction.Act());
        }
        Assert.That(sent, Is.EqualTo(stream ? 1 : 0));
    }

    [TestCase(null, false)]
    [TestCase(2, false)]
    [TestCase(null, true)]
    [TestCase(2, true)]
    public void RepeatedGenerator_BothModesPairCurrentRows(int? workers, bool stream)
    {
        var round = 0;
        using var transaction = Create(
            () => [new Data<object> { Body = ++round }],
            stream,
            workers,
            3
        );
        var result = transaction.Act();
        Assert.That(result.Input!.Select(x => x.Body), Is.EqualTo(new[] { 1, 2, 3 }));
        Assert.That(result.Output!.Select(x => x!.Body), Is.EqualTo(new[] { 1, 2, 3 }));
        Assert.That(result.Input!.Select(x => x.MetaData!.IoMatchIndex), Is.All.Zero);
    }

    [TestCase(null)]
    [TestCase(1)]
    [TestCase(4)]
    public void RepeatedGenerator_LimitedCapture_ReleasesCompletedLookupHistory(int? workers)
    {
        var round = 0;
        var sent = 0;
        var peakBetweenIterations = 0;
        Transaction? running = null;
        IEnumerable<Data<object>> CreateBatch()
        {
            if (round > 1)
                peakBetweenIterations = Math.Max(peakBetweenIterations, Retained(running!).Count);
            round++;
            return Enumerable.Range(0, 13).Select(i => new Data<object> { Body = round * 100 + i });
        }

        using var transaction = Create(
            CreateBatch,
            false,
            workers,
            100,
            request: () => Interlocked.Increment(ref sent),
            captureLimit: 19
        );
        running = transaction;
        var result = transaction.Act();

        Assert.That(sent, Is.EqualTo(1300));
        Assert.That(result.Input, Has.Count.EqualTo(19));
        Assert.That(result.Output, Has.Count.EqualTo(19));
        // Iterations are serial. The parallel workers in the second iteration may finish in any order.
        var inputs = result.Input!.ToArray();
        Assert.That(
            inputs.Take(13).Select(row => row.Body),
            Is.EquivalentTo(Enumerable.Range(100, 13))
        );
        Assert.That(inputs.Skip(13).Select(row => row.Body), Is.All.InRange(200, 212));
        Assert.That(inputs.Select(row => row.Body), Is.Unique);
        Assert.That(inputs.All(row => (int)row.Body! % 100 == row.MetaData!.IoMatchIndex), Is.True);
        Assert.That(
            result.Output!.Select(row => (row!.Body, row.MetaData!.IoMatchIndex)),
            Is.EquivalentTo(inputs.Select(row => (row.Body, row.MetaData!.IoMatchIndex)))
        );
        Assert.That(Retained(transaction), Is.Empty);
        Assert.That(peakBetweenIterations, Is.Zero);
    }

    [TestCase(null)]
    [TestCase(4)]
    public void RepeatedGenerator_VariableLengthBatches_KeepsEveryCurrentInput(int? workers)
    {
        var round = 0;
        var rows = new[]
        {
            new[] { 1, 2 },
            Array.Empty<int>(),
            new[] { 3, 4, 5, 6, 7 },
            new[] { 8 },
        };
        using var transaction = Create(
            () => rows[round++].Select(i => new Data<object> { Body = i }),
            false,
            workers,
            rows.Length
        );

        var data = transaction.Act();

        Assert.That(data.Input!.Select(row => row.Body), Is.EquivalentTo(Enumerable.Range(1, 8)));
        Assert.That(data.Output!.Select(row => row!.Body), Is.EquivalentTo(Enumerable.Range(1, 8)));
        Assert.That(Retained(transaction), Is.Empty);
    }
}
