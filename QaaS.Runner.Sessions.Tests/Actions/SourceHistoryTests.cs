using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Hooks.Generator;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.CommunicationDataObjects;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Runner.Sessions.Actions.Transactions;
using QaaS.Runner.Sessions.Extensions;
using SinglePublisher = QaaS.Runner.Sessions.Actions.Publishers.Publisher;

namespace QaaS.Runner.Sessions.Tests.Actions;

[TestFixture]
public class SourceHistoryTests
{
    [TestCase(0)]
    [TestCase(257)]
    public void RunningHistory_CompletionPreservesPendingRowsForTheInstalledSdk(int count)
    {
        var live = new RunningCommunicationData<object>();
        var rows = Enumerable
            .Range(0, count)
            .Select(i => new DetailedData<object> { Body = i })
            .ToArray();
        foreach (var row in rows)
            RunningHistory.Record(live, row);
        RunningHistory.Complete(live);

        using var signals = live.Data;
        using var cancellation = live.DataCancellationTokenSource;
        Assert.That(signals.IsAddingCompleted, Is.True);
        Assert.That(signals.Count, Is.EqualTo(count));
        Assert.That(live.GetData(), Is.EqualTo(rows));
        Assert.That(signals.IsCompleted, Is.True);
        Assert.That(live.GetData(), Is.EqualTo(rows));
        Assert.That(live.Queue, Is.EqualTo(rows));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Generators_KeepTransactionHistoryFixedAndRefreshPublisherHistoryAtRetrieval(
        bool transaction
    )
    {
        var first = new SessionData
        {
            Name = "first",
            Inputs = [],
            Outputs = [],
            SessionFailures = [],
        };
        var second = new SessionData
        {
            Name = "second",
            Inputs = [],
            Outputs = [],
            SessionFailures = [],
        };
        var history = new List<SessionData?>();
        var snapshots = new List<IImmutableList<SessionData>>();
        var generator = new Mock<IGenerator>();
        generator
            .Setup(h =>
                h.Generate(
                    It.IsAny<IImmutableList<SessionData>>(),
                    It.IsAny<IImmutableList<DataSource>>()
                )
            )
            .Returns<IImmutableList<SessionData>, IImmutableList<DataSource>>(
                (seen, _) =>
                {
                    snapshots.Add(seen);
                    if (snapshots.Count == 1)
                        history.AddRange([null, first]);
                    else if (snapshots.Count == 2)
                        history[1] = second;
                    return new[] { new Data<object> { Body = snapshots.Count } };
                }
            );
        string[] names = ["a", "b", "c"];
        var sources = names
            .Select(name => new DataSource
            {
                Name = name,
                DataSourceList = ImmutableList<DataSource>.Empty,
                Lazy = true,
                Generator = generator.Object,
            })
            .ToList();

        if (transaction)
        {
            var client = new Mock<ITransactor>();
            client
                .Setup(c => c.Transact(It.IsAny<Data<object>>()))
                .Returns<Data<object>>(item => new Tuple<
                    DetailedData<object>,
                    DetailedData<object>?
                >(item.CloneDetailed(), null));
            using var tx = new Transaction(
                "tx",
                client.Object,
                0,
                new DataFilter(),
                new DataFilter(),
                null,
                false,
                null,
                1,
                0,
                null,
                null,
                null,
                [],
                names,
                NullLogger.Instance
            );
            tx.InitializeIterableSerializableSaveIterator(history, sources);
            Assert.That(snapshots, Is.Empty);
            tx.Act();
        }
        else
        {
            var client = new Mock<ISender>();
            client
                .Setup(c => c.Send(It.IsAny<Data<object>>()))
                .Returns<Data<object>>(item => item.CloneDetailed());
            using var pub = new SinglePublisher(
                "pub",
                client.Object,
                0,
                new DataFilter(),
                null,
                false,
                null,
                1,
                0,
                null,
                [],
                names,
                NullLogger.Instance
            );
            pub.InitializeIterableSerializableSaveIterator(history, sources);
            Assert.That(snapshots, Is.Empty);
            pub.Act();
        }

        Assert.That(snapshots, Has.Count.EqualTo(3));
        Assert.That(snapshots[0], Is.Empty);
        Assert.That(history[1], Is.SameAs(second));
        if (transaction)
        {
            Assert.That(snapshots[1], Is.SameAs(snapshots[0]));
            Assert.That(snapshots[2], Is.SameAs(snapshots[0]));
        }
        else
        {
            Assert.That(snapshots[1].Single(), Is.SameAs(first));
            Assert.That(snapshots[2].Single(), Is.SameAs(second));
        }
    }
}
