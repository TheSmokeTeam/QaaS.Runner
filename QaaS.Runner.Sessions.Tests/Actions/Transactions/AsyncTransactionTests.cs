using System.Collections.Concurrent;
using System.Collections.Immutable;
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
using QaaS.Runner.Sessions.Tests.Actions.Utils;

namespace QaaS.Runner.Sessions.Tests.Actions.Transactions;

[TestFixture]
public class AsyncTransactionTests
{
    private sealed class Echo(Func<int, Task> send) : ITransactor
    {
        public SerializationType? GetInputCommunicationSerializationType() => null;

        public SerializationType? GetOutputCommunicationSerializationType() => null;

        public Tuple<DetailedData<object>, DetailedData<object>?> Transact(Data<object> request) =>
            throw new InvalidOperationException("Synchronous path");

        public async Task<Tuple<DetailedData<object>, DetailedData<object>?>> TransactAsync(
            Data<object> request
        )
        {
            var n = (int)request.Body!;
            var input = request.CloneDetailed();
            await send(n).ConfigureAwait(false);
            return new(input, n % 5 == 0 ? null : request.CloneDetailed());
        }
    }

    private static Transaction Create(
        ITransactor protocol,
        int? workers,
        bool stream,
        Func<IEnumerable<int>> source,
        Policy? policy = null,
        int iterations = 1,
        int? limit = null,
        IDisposable? ownedResource = null
    )
    {
        var generator = new Mock<IGenerator>();
        generator
            .Setup(x =>
                x.Generate(
                    It.IsAny<IImmutableList<SessionData>>(),
                    It.IsAny<IImmutableList<DataSource>>()
                )
            )
            .Returns(() => source().Select(n => new Data<object> { Body = n }));
        var tx = new Transaction(
            "Echo",
            protocol,
            1,
            new DataFilter(),
            new DataFilter(),
            policy,
            false,
            workers,
            iterations,
            0,
            null,
            null,
            null,
            [],
            ["batch"],
            NullLogger.Instance,
            false,
            ownedResource
        )
        {
            AsyncRequests = true,
            StreamInputs = stream,
            CaptureLimit = limit,
        };
        tx.InitializeIterableSerializableSaveIterator(
            [],
            [
                new DataSource
                {
                    Name = "batch",
                    DataSourceList = [],
                    Generator = generator.Object,
                    Lazy = true,
                },
            ]
        );
        return tx;
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task LastResponse_ReleasesCallbackBeforeSessionCleanup(bool fail)
    {
        // Some native clients run user continuations inline and wait for these
        // callbacks to return when the channel is closed.
        var response = new TaskCompletionSource();
        var owner = new Mock<IDisposable>();
        owner.As<IAsyncDisposable>();
        var protocol = new Echo(_ => response.Task);
        var transaction = Create(protocol, null, true, () => [1], ownedResource: owner.Object);
        var callbackThread = 0;
        var onCallback = false;

        async Task RunSessionAsync()
        {
            try
            {
                await transaction.ActAsync().ConfigureAwait(false);
                Assert.That(fail, Is.False);
            }
            catch (InvalidOperationException error) when (fail && error.Message == "Rejected")
            {
                // The original transport failure must reach the caller.
            }
            finally
            {
                onCallback =
                    Environment.CurrentManagedThreadId == Volatile.Read(ref callbackThread);
                transaction.Dispose();
            }
        }

        var session = RunSessionAsync();
        Assert.That(session.IsCompleted, Is.False);
        await Task.Run(() =>
        {
            Volatile.Write(ref callbackThread, Environment.CurrentManagedThreadId);
            try
            {
                if (fail)
                    response.SetException(new InvalidOperationException("Rejected"));
                else
                    response.SetResult();
            }
            finally
            {
                Volatile.Write(ref callbackThread, 0);
            }
        });
        await session;
        Assert.That(onCallback, Is.False);
        owner.Verify(client => client.Dispose(), Times.Once);
    }

    [Test]
    public void AsyncRequests_IsIndependentOfStreaming_AndClones()
    {
        var builder = new TransactionBuilder().WithStreamingInputs();
        Assert.That(builder.AsyncRequests, Is.False);
        var snapshot = builder.WithAsyncRequests().Clone();
        builder.WithAsyncRequests(false);
        Assert.That(snapshot.AsyncRequests, Is.True);
        Assert.That(builder.AsyncRequests, Is.False);
        Assert.That(builder.StreamInputs, Is.True);
    }

    [TestCase(null, false)]
    [TestCase(1, true)]
    [TestCase(4, false)]
    [TestCase(4, true)]
    public async Task Session_WaitsForEveryInFlightRequest_AndPairsCurrentInputs(
        int? workers,
        bool stream
    )
    {
        var entered = 0;
        var active = 0;
        var round = 0;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var expected = workers ?? 1;
        var protocol = new Echo(async _ =>
        {
            if (Interlocked.Increment(ref active) > expected)
                throw new InvalidOperationException("Too many in flight");
            if (Interlocked.Increment(ref entered) == expected)
                ready.TrySetResult();
            await resume.Task;
            Interlocked.Decrement(ref active);
        });

        using var tx = Create(
            protocol,
            workers,
            stream,
            () => Enumerable.Range(100 * ++round, 20),
            iterations: 3
        );
        var failures = new ConcurrentBag<ActionFailure>();
        var result = SessionExtensions.CreateTaskFromAction(
            CreationalFunctions.CreateContext("S", []),
            tx,
            "S",
            failures
        );
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(result.IsCompleted, Is.False);
            Assert.That(entered, Is.EqualTo(expected));
        }
        finally
        {
            resume.TrySetResult();
        }
        var completed = await result.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(failures, Is.Empty);
        Assert.That(completed, Is.Not.Null);
        var data = completed!.Item2;
        Assert.That(entered, Is.EqualTo(60));
        Assert.That(active, Is.Zero);
        var requests = data.Input!.Select(row => ((int)row.Body!, row.MetaData!.IoMatchIndex))
            .ToArray();
        Assert.That(requests.Length, Is.EqualTo(60));
        Assert.That(requests, Is.Unique);
        Assert.That(requests.All(x => x.Item1 % 100 == x.Item2), Is.True);
        Assert.That(
            data.Output!.Select(row => ((int)row!.Body!, row.MetaData!.IoMatchIndex)),
            Is.EquivalentTo(requests.Where(row => row.Item1 % 5 != 0))
        );
    }

    [TestCase(null)]
    [TestCase(1)]
    [TestCase(4)]
    public async Task CountStop_DrainsWorkers_WithoutKeepingMoreThanTheCaptureLimit(int? workers)
    {
        var read = 0;
        var sent = 0;
        var protocol = new Echo(async _ =>
        {
            await Task.Yield();
            Interlocked.Increment(ref sent);
        });
        using var tx = Create(
            protocol,
            workers,
            true,
            () => Enumerable.Range(1, 8000).Select(_ => ++read),
            new CountPolicy(20),
            iterations: 2,
            limit: 5
        );

        var result = await tx.ActAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(sent, Is.InRange(20, 19 + (workers ?? 1)));
        Assert.That(read, Is.EqualTo(sent));
        Assert.That(result.Input, Has.Count.EqualTo(5));
        Assert.That(
            result.Output!.Select(row => row!.Body),
            Is.EquivalentTo(result.Input!.Select(row => row.Body).Where(v => (int)v! % 5 != 0))
        );
    }

    [Test]
    public void PolicyStop_DoesNotHideAConcurrentTransportFailure()
    {
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        var protocol = new Echo(async n =>
        {
            if (Interlocked.Increment(ref entered) == 2)
                both.TrySetResult();
            await both.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (n == 2)
                throw new IOException("connection lost");
        });
        using var tx = Create(protocol, 2, true, () => [1, 2], new CountPolicy(1));

        var failure = Assert.ThrowsAsync<AggregateException>(() => tx.ActAsync());
        Assert.That(
            failure!.Flatten().InnerExceptions.OfType<IOException>().Single().Message,
            Is.EqualTo("connection lost")
        );
    }

    [TestCase(false)]
    [TestCase(true)]
    public void InputFailure_IsOnlyPartialWhenStreaming(bool stream)
    {
        static IEnumerable<int> Incomplete()
        {
            yield return 7;
            throw new FormatException("incomplete source");
        }
        var sent = 0;
        using var tx = Create(
            new Echo(_ =>
            {
                sent++;
                return Task.CompletedTask;
            }),
            1,
            stream,
            Incomplete
        );
        if (stream)
        {
            var error = Assert.ThrowsAsync<AggregateException>(() => tx.ActAsync());
            Assert.That(error!.InnerException, Is.TypeOf<FormatException>());
        }
        else
            Assert.ThrowsAsync<FormatException>(() => tx.ActAsync());
        Assert.That(sent, Is.EqualTo(stream ? 1 : 0));
    }

    [Test]
    public void UnsupportedTransactor_FailsBeforeReadingAnyInput()
    {
        var read = false;
        using var tx = Create(
            new Mock<ITransactor>().Object,
            1,
            false,
            () =>
            {
                read = true;
                return [1];
            }
        );
        var error = Assert.ThrowsAsync<NotSupportedException>(() => tx.ActAsync());
        Assert.That(error!.Message, Does.Contain("AsyncRequests"));
        Assert.That(read, Is.False);
    }
}
