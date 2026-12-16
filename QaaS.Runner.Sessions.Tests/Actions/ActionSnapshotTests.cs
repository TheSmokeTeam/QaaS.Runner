using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using QaaS.Framework.Protocols.ConfigurationObjects.RabbitMq;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.ConfigurationObjects;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Hooks.Generator;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.SDK.Session.MetaDataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Framework.Serialization;
using QaaS.Runner.Sessions.Actions;
using QaaS.Runner.Sessions.Actions.Consumers.Builders;
using QaaS.Runner.Sessions.Actions.Transactions;
using QaaS.Runner.Sessions.RuntimeOverrides;
using QaaS.Runner.Sessions.Session;
using QaaS.Runner.Sessions.Tests.Actions.Utils;
using SingleConsumer = QaaS.Runner.Sessions.Actions.Consumers.Consumer;

namespace QaaS.Runner.Sessions.Tests.Actions;

[TestFixture]
public class ActionSnapshotTests
{
    private static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private sealed class FixedOutput(List<DetailedData<object>?> rows)
        : StagedAction("receive", 0, null, NullLogger.Instance)
    {
        internal override InternalCommunicationData<object> Act() =>
            new() { Output = rows, OutputSerializationType = SerializationType.Json };

        internal override void ExportRunningCommunicationData(
            InternalContext context,
            string sessionName
        ) { }

        protected internal override void LogData(
            InternalCommunicationData<object> actData,
            DetailedData<object> itemBeforeSerialization,
            InputOutputState? saveAt = null
        ) => throw new NotSupportedException();
    }

    [TestCase(0, false)]
    [TestCase(3, false)]
    [TestCase(3, true)]
    [TestCase(0, true)]
    public async Task SessionOutputs_CopyTheListAndKeepOnlyNonNullRowsInOrder(int count, bool gaps)
    {
        const string name = "snapshot";
        var context = CreationalFunctions.CreateContext(name, []);
        var stage = new Stage(context, [], name, 0, 0, 0);
        var expected = Enumerable
            .Range(0, count)
            .Select(i => new DetailedData<object> { Body = i })
            .ToArray();
        List<DetailedData<object>?> rows = [];
        foreach (var row in expected)
        {
            if (gaps)
                rows.Add(null);
            rows.Add(row);
        }
        if (gaps)
            rows.Add(null);
        stage.AddCommunication(new FixedOutput(rows));
        var session = new Sessions.Session.Session(
            name,
            0,
            true,
            0,
            0,
            new() { [0] = stage },
            [],
            context,
            []
        );

        var data = await session.RunAsync(context.ExecutionData);
        var output = data!.Outputs!.Single();
        Assert.That(data.SessionFailures, Is.Empty);
        Assert.That(output.Name, Is.EqualTo("receive"));
        Assert.That(output.SerializationType, Is.EqualTo(SerializationType.Json));
        Assert.That(output.Data, Is.Not.SameAs(rows));
        rows.Clear();
        Assert.That(output.Data, Is.EqualTo(expected));
        for (var i = 0; i < count; i++)
            Assert.That(output.Data[i], Is.SameAs(expected[i]));
    }

    private sealed record Envelope(string Id) : DetailedData<object>;

    [Test]
    public void Consumer_OnlyReusesCompleteFactoryRowsAndRespectsUpdatedFilters(
        [Values] bool injected,
        [Values] bool body,
        [Values] bool timestamp,
        [Values] bool metadata
    )
    {
        var context = CreationalFunctions.CreateContext("session", []);
        var config = new RabbitMqReaderConfig { Host = "127.0.0.1", QueueName = "queue" };
        using var supplied = injected ? new RabbitMqProtocol(config, context.Logger) : null;
        if (injected)
            context.SetSessionActionOverrides(
                new SessionActionOverrides { Consumer = _ => (supplied, null) }
            );

        var filter = new DataFilter();
        List<ActionFailure> failures = [];
        using var action = new ConsumerBuilder()
            .Named("read")
            .WithTimeout(0)
            .FilterData(filter)
            .Configure(config)
            .Build(context, failures, "session");
        Assert.That(failures, Is.Empty);
        Assert.That(action, Is.Not.Null);
        var wire = new DetailedData<object>
        {
            Body = new byte[10],
            Timestamp = Epoch,
            MetaData = new MetaData(),
        };
        var data = new InternalCommunicationData<object> { Output = [] };

        filter.Body = body;
        filter.Timestamp = timestamp;
        filter.MetaData = metadata;
        action!.LogData(data, wire);
        var saved = data.Output.Single()!;
        Assert.That(
            ReferenceEquals(saved, wire),
            Is.EqualTo(!injected && body && timestamp && metadata)
        );
        Assert.That(saved.Body, Is.SameAs(body ? wire.Body : null));
        Assert.That(saved.Timestamp, Is.EqualTo(timestamp ? Epoch : (DateTime?)null));
        Assert.That(saved.MetaData, Is.SameAs(metadata ? wire.MetaData : null));

        var derived = new Envelope("custom")
        {
            Body = wire.Body,
            Timestamp = Epoch,
            MetaData = wire.MetaData,
        };
        action.LogData(data, derived);
        Assert.That(data.Output.Last(), Is.Not.SameAs(derived));
        Assert.That(
            data.Output.Last(),
            Is.EqualTo(
                new Envelope("custom")
                {
                    Body = saved.Body,
                    Timestamp = saved.Timestamp,
                    MetaData = saved.MetaData,
                }
            )
        );
    }

    [Test]
    public void Collector_FiltersInOrderWithoutReusingRowsFromCustomFetchers(
        [Values] bool body,
        [Values] bool timestamp,
        [Values] bool metadata
    )
    {
        var row = new DetailedData<object>
        {
            Body = new object(),
            Timestamp = Epoch,
            MetaData = new MetaData(),
        };
        var extra = new Envelope("custom")
        {
            Body = new object(),
            Timestamp = Epoch,
            MetaData = new MetaData(),
        };
        DetailedData<object>[] rows = [row, extra, row];
        var filter = new DataFilter
        {
            Body = body,
            Timestamp = timestamp,
            MetaData = metadata,
        };
        var fetcher = new Mock<IFetcher>();
        var fetch = fetcher.Setup(f => f.Collect(Epoch, Epoch));
        using var action = new Sessions.Actions.Collectors.Collector(
            "samples",
            fetcher.Object,
            filter,
            0,
            0,
            1,
            NullLogger.Instance
        );
        action.SetCollectionTimes(Epoch, Epoch);

        void Check(IEnumerable<DetailedData<object>> source)
        {
            fetch.Returns(source);
            var output = action.Act().Output!;
            Assert.That(output, Has.Count.EqualTo(rows.Length));
            for (var i = 0; i < rows.Length; i++)
            {
                var next = output[i]!;
                Assert.That(next, Is.Not.SameAs(rows[i]));
                Assert.That(next.Body, Is.SameAs(body ? rows[i].Body : null));
                Assert.That(next.Timestamp, Is.EqualTo(timestamp ? Epoch : (DateTime?)null));
                Assert.That(next.MetaData, Is.SameAs(metadata ? rows[i].MetaData : null));
            }
            Assert.That(output[1], Is.TypeOf<Envelope>());
            Assert.That(output[0], Is.Not.SameAs(output[2]));
        }

        Check(rows);
        Check(rows.ToList());
        Check(rows.Select(item => item));
        Assert.That(row.Body, Is.Not.Null);
        Assert.That(extra.MetaData, Is.Not.Null);
    }

    [Test]
    public void Collector_RespectsPerRowChangesFromALazyFetcher()
    {
        var filter = new DataFilter();
        var row = new Envelope("source") { Body = "visible", Timestamp = Epoch };
        IEnumerable<DetailedData<object>> Source()
        {
            yield return row;
            filter.Body = false;
            yield return row;
        }

        var fetcher = new Mock<IFetcher>();
        fetcher.Setup(f => f.Collect(Epoch, Epoch)).Returns(Source);
        using var action = new Sessions.Actions.Collectors.Collector(
            "samples",
            fetcher.Object,
            filter,
            0,
            0,
            1,
            NullLogger.Instance
        );
        action.SetCollectionTimes(Epoch, Epoch);
        var output = action.Act().Output!;
        Assert.That(output.Select(r => r!.Body), Is.EqualTo(new object?[] { "visible", null }));
        Assert.That(row.Body, Is.EqualTo("visible"));
        fetcher.Verify(f => f.Collect(Epoch, Epoch), Times.Once);
    }

    private static StagedAction ReadAction(bool transaction, DataFilter filter) =>
        transaction
            ? new Transaction(
                "tx",
                Mock.Of<ITransactor>(),
                0,
                new DataFilter(),
                filter,
                null,
                false,
                null,
                1,
                0,
                null,
                SerializationType.Json,
                typeof(int),
                null,
                null,
                NullLogger.Instance
            )
            : new SingleConsumer(
                "consume",
                Mock.Of<IReader>(),
                TimeSpan.Zero,
                null,
                0,
                null,
                filter,
                SerializationType.Json,
                typeof(int),
                NullLogger.Instance
            );

    [Test]
    public void Output_WithTypedDeserializer_RespectsEveryFilterAndDoesNotChangeTheWireData(
        [Values] bool transaction,
        [Values] bool body,
        [Values] bool timestamp,
        [Values] bool metadata
    )
    {
        var filter = new DataFilter
        {
            Body = body,
            Timestamp = timestamp,
            MetaData = metadata,
        };
        using var action = ReadAction(transaction, filter);
        var wire = new DetailedData<object>
        {
            Body = "42"u8.ToArray(),
            Timestamp = Epoch,
            MetaData = new MetaData { IoMatchIndex = 3 },
        };
        var data = new InternalCommunicationData<object> { Output = [] };
        action.LogData(data, wire, InputOutputState.OnlyOutput);
        var saved = data.Output.Single()!;
        Assert.That(saved, Is.Not.SameAs(wire));
        Assert.That(saved.Body, Is.EqualTo(body ? (object)42 : null));
        Assert.That(saved.Timestamp, Is.EqualTo(timestamp ? Epoch : (DateTime?)null));
        Assert.That(saved.MetaData, Is.SameAs(metadata ? wire.MetaData : null));
        Assert.That(wire.Body, Is.EqualTo("42"u8.ToArray()));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Output_FilteredBody_StillPerformsCastsAndDeserialization(bool transaction)
    {
        using var action = ReadAction(transaction, new DataFilter { Body = false });
        var data = new InternalCommunicationData<object> { Output = [] };
        void Log(object? body) =>
            action.LogData(
                data,
                new DetailedData<object> { Body = body },
                InputOutputState.OnlyOutput
            );
        var invalid = Assert.Throws<InvalidCastException>(() => Log("wrong type"));
        Assert.That(invalid!.InnerException, Is.TypeOf<InvalidCastException>());
        Assert.Throws<JsonException>(() => Log("{bad"u8.ToArray()));
        Assert.That(data.Output, Is.Empty);
        Log(null);
        Assert.That(data.Output.Single()!.Body, Is.Null);
    }

    [TestCase(null)]
    [TestCase(2)]
    public void Transaction_AddsIndicesToBothSnapshotsAndSuppliesUtcWithoutMutatingTheResponse(
        int? parallelism
    )
    {
        var raw = new DetailedData<object>
        {
            Body = "ok",
            MetaData = new MetaData { IoMatchIndex = 91 },
        };
        var client = new Mock<ITransactor>();
        client
            .Setup(c => c.Transact(It.IsAny<Data<object>>()))
            .Returns(new Tuple<DetailedData<object>, DetailedData<object>?>(raw, raw));
        var generator = new Mock<IGenerator>();
        generator
            .Setup(g =>
                g.Generate(
                    It.IsAny<IImmutableList<SessionData>>(),
                    It.IsAny<IImmutableList<DataSource>>()
                )
            )
            .Returns(Enumerable.Range(0, 17).Select(i => new Data<object> { Body = i }));
        var source = new DataSource
        {
            Name = "payload",
            Lazy = true,
            DataSourceList = ImmutableList<DataSource>.Empty,
            Generator = generator.Object,
        };
        using var action = new Transaction(
            "tx",
            client.Object,
            0,
            new DataFilter(),
            new DataFilter(),
            null,
            false,
            parallelism,
            1,
            0,
            null,
            null,
            null,
            [],
            ["payload"],
            NullLogger.Instance
        );
        action.InitializeIterableSerializableSaveIterator([], [source]);
        var result = action.Act();
        var before = result.Input!.OrderBy(row => row.MetaData!.IoMatchIndex).ToArray();
        var after = result.Output!.OrderBy(row => row!.MetaData!.IoMatchIndex).ToArray();
        Assert.That(before, Has.Length.EqualTo(17));
        Assert.That(after, Has.Length.EqualTo(17));
        for (int i = 0; i < before.Length; i++)
        {
            Assert.That(before[i].Body, Is.EqualTo(i));
            Assert.That(before[i].MetaData!.IoMatchIndex, Is.EqualTo(i));
            Assert.That(after[i]!.MetaData!.IoMatchIndex, Is.EqualTo(i));
            Assert.That(after[i]!.Body, Is.EqualTo("ok"));
            Assert.That(before[i].Timestamp?.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(after[i]!.Timestamp?.Kind, Is.EqualTo(DateTimeKind.Utc));
        }
        Assert.That(raw.MetaData.IoMatchIndex, Is.EqualTo(91));
        Assert.That(raw.Timestamp, Is.Null);
    }

    private sealed class ObservingTransaction(ITransactor client, DataFilter filter)
        : Transaction(
            "custom",
            client,
            0,
            filter,
            filter,
            null,
            false,
            null,
            1,
            0,
            null,
            SerializationType.Json,
            typeof(int),
            [],
            ["source"],
            NullLogger.Instance
        )
    {
        public List<(InputOutputState? Direction, DetailedData<object> Message)> Observed { get; } =
        [];

        protected internal override void LogData(
            InternalCommunicationData<object> actData,
            DetailedData<object> itemBeforeSerialization,
            InputOutputState? saveData = null
        )
        {
            Observed.Add((saveData, itemBeforeSerialization));
            base.LogData(actData, itemBeforeSerialization, saveData);
        }
    }

    [Test]
    public void Transaction_LogOverrideSeesIndexedWireSnapshotsBeforeFilteringAndDeserialization()
    {
        var bytes = "42"u8.ToArray();
        var response = new DetailedData<object> { Body = bytes, Timestamp = Epoch };
        var client = new Mock<ITransactor>();
        client
            .Setup(c => c.Transact(It.IsAny<Data<object>>()))
            .Returns(new Tuple<DetailedData<object>, DetailedData<object>?>(response, response));
        var generator = new Mock<IGenerator>();
        generator
            .Setup(g =>
                g.Generate(
                    It.IsAny<IImmutableList<SessionData>>(),
                    It.IsAny<IImmutableList<DataSource>>()
                )
            )
            .Returns([new Data<object> { Body = "order" }]);
        var filter = new DataFilter { MetaData = false, Timestamp = false };
        using var action = new ObservingTransaction(client.Object, filter);
        action.InitializeIterableSerializableSaveIterator(
            [],
            [
                new DataSource
                {
                    Name = "source",
                    Generator = generator.Object,
                    Lazy = true,
                    DataSourceList = ImmutableList<DataSource>.Empty,
                },
            ]
        );

        var saved = action.Act();

        Assert.That(
            action.Observed.Select(x => x.Direction),
            Is.EqualTo(new[] { InputOutputState.OnlyInput, InputOutputState.OnlyOutput })
        );
        Assert.That(action.Observed[0].Message.Body, Is.EqualTo("order"));
        Assert.That(action.Observed[1].Message.Body, Is.SameAs(bytes));
        Assert.That(action.Observed.Select(x => x.Message.MetaData?.IoMatchIndex), Is.All.Zero);
        Assert.That(action.Observed.Select(x => x.Message.Timestamp), Is.All.EqualTo(Epoch));
        Assert.That(saved.Input!.Single().MetaData, Is.Null);
        var output = saved.Output!.Single()!;
        Assert.That(output.MetaData, Is.Null);
        Assert.That(output.Timestamp, Is.Null);
        Assert.That(output.Body, Is.EqualTo(42));
    }
}
