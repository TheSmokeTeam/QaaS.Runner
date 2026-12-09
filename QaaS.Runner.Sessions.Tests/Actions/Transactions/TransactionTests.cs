using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using Microsoft.Extensions.Configuration;
using Moq;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using QaaS.Framework.Policies;
using QaaS.Framework.Protocols.ConfigurationObjects.Http;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Hooks.Generator;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Framework.Serialization;
using QaaS.Runner.Sessions.Actions;
using QaaS.Runner.Sessions.Extensions;
using QaaS.Runner.Sessions.Tests.Actions.Utils;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;

namespace QaaS.Runner.Sessions.Tests.Actions.Transactions;

[TestFixture]
public class TransactionTests
{
    private const int DefaultTestMessagesPerSecond = 100_000;
    private static Mock<ITransactor> _transactor = null!;
    private static List<Data<object>> _infoSent = null!;

    [
        Test,
        TestCaseSource(
            typeof(TestResourceDataSources),
            nameof(TestResourceDataSources.ValidDataSourceNamesAndAppropriateFilters)
        )
    ]
    public void TestTransactAndInitializeIterableSerializableSaveIterator_ReceivesValidDataSourceNamesAndAppropriateFiltersAndLoopPolicy_SendsTheProperDataToTheSenderObject(
        List<string> names,
        List<string> patterns,
        List<DataSource> dataSources,
        List<Data<object>> expectedData
    )
    {
        // Arrange
        var amountOfDataToSend = expectedData.Count * 2;
        var transactor = CreationalFunctions.CreateTransactorWithLoop(
            ref _transactor!,
            "test data",
            ref _infoSent,
            patterns.ToArray(),
            names.ToArray(),
            amountOfDataToSend
        );

        // Act
        transactor.InitializeIterableSerializableSaveIterator([], dataSources);
        transactor.Act();

        // Assert
        var orderedExpectedData = expectedData.SelectMany(d => new[] { d.Body, d.Body }).Order();
        var orderedReceivedData = _infoSent.Select(d => d.Body).Order();
        CollectionAssert.AreEqual(orderedExpectedData, orderedReceivedData);
    }

    private static Sessions.Actions.Transactions.Transaction InitTransactorWithIterations(
        string[]? dsPatterns,
        string[]? dsNames,
        int numberOfIterations,
        string dataToGet,
        int msgPerSec = DefaultTestMessagesPerSecond
    )
    {
        _infoSent = CreationalFunctions.InitTransactor(ref _transactor!, dataToGet);

        return new Sessions.Actions.Transactions.Transaction(
            "TestPub",
            _transactor!.Object,
            0,
            new DataFilter()
            {
                Body = true,
                Timestamp = true,
                MetaData = false,
            },
            new DataFilter()
            {
                Body = true,
                Timestamp = true,
                MetaData = false,
            },
            new LoadBalancePolicy(msgPerSec, 1000),
            false,
            null,
            numberOfIterations,
            0,
            null,
            null,
            null,
            dsPatterns,
            dsNames,
            new SerilogLoggerFactory(
                new LoggerConfiguration()
                    .MinimumLevel.Is(LogEventLevel.Information)
                    .WriteTo.Console()
                    .CreateLogger()
            ).CreateLogger("DefaultLogger")
        );
    }

    [
        Test,
        TestCaseSource(
            typeof(TestResourceDataSources),
            nameof(TestResourceDataSources.ValidDataSourceNamesAndAppropriateFilters)
        )
    ]
    public void TestTransact_ReceivesValidDataSourceNamesAndAppropriateFiltersAndIterationsPolicy_SendsTheProperDataToTheSenderObject(
        List<string> names,
        List<string> patterns,
        List<DataSource> dataSources,
        List<Data<object>> expectedData
    )
    {
        // Arrange
        const int iterationNumber = 2;
        var transactor = InitTransactorWithIterations(
            patterns.ToArray(),
            names.ToArray(),
            iterationNumber,
            "test data"
        );

        // Act
        transactor.InitializeIterableSerializableSaveIterator([], dataSources);
        transactor.Act();

        // Assert
        _transactor!.Verify(
            t => t.Transact(It.IsAny<Data<object>>()),
            Times.Exactly(expectedData.Count * iterationNumber)
        );
    }

    [
        Test,
        TestCaseSource(
            typeof(TestResourceDataSources),
            nameof(TestResourceDataSources.ValidDataSourceNamesAndAppropriateFilters)
        )
    ]
    public void TestExportRunningCommunicationData_ReceivesRcdToExport_ExportTheGivenDataToTheRcd(
        List<string> names,
        List<string> patterns,
        List<DataSource> dataSources,
        List<Data<object>> expectedData
    )
    {
        // Arrange
        const string sessionName = "test session";
        var context = CreationalFunctions.CreateContext(sessionName, dataSources);
        var transactor = InitTransactorWithIterations(
            patterns.ToArray(),
            names.ToArray(),
            1,
            "test data"
        );

        // Act
        transactor.ExportRunningCommunicationData(context, sessionName);
        transactor.InitializeIterableSerializableSaveIterator([], dataSources);
        transactor.Act();

        // Arrange
        var expectedSentData = expectedData.Select(d => d.Body).Order().ToList();
        var expectedReceivedData = Enumerable.Repeat("test data", expectedData.Count).ToList();
        var receivedData = context
            .InternalRunningSessions.RunningSessionsDict[sessionName]
            .Outputs![0]
            .Data.Select(d => d!.Body)
            .Order()
            .ToList();
        var sentData = context
            .InternalRunningSessions.RunningSessionsDict[sessionName]
            .Inputs![0]
            .Data.Select(d => d!.Body)
            .Order()
            .ToList();
        CollectionAssert.AreEqual(expectedReceivedData, receivedData);
        CollectionAssert.AreEqual(expectedSentData, sentData);
    }

    [Test]
    public void TestExportRunningCommunicationData_PreservesTransactionMetadataOnExportedOutputs()
    {
        const string sessionName = "test session";
        var context = CreationalFunctions.CreateContext(sessionName, []);
        var transaction = InitTransactorWithIterations([], [], 1, "test data");

        transaction.ExportRunningCommunicationData(context, sessionName);

        var inputRcd = context.InternalRunningSessions.RunningSessionsDict[sessionName].Inputs![0];
        var outputRcd = context.InternalRunningSessions.RunningSessionsDict[sessionName].Outputs![
            0
        ];

        Assert.That(inputRcd.Name, Is.EqualTo("TestPub"));
        Assert.That(outputRcd.Name, Is.EqualTo("TestPub"));
        Assert.That(
            outputRcd.SerializationType,
            Is.EqualTo(
                transaction
                    .GetType()
                    .GetMethod(
                        "GetOutputCommunicationSerializationType",
                        System.Reflection.BindingFlags.NonPublic
                            | System.Reflection.BindingFlags.Instance
                    )!
                    .Invoke(transaction, null)
            )
        );
    }

    [Test]
    public void Act_WithEmptyRequestAndSerializer_TransactsOncePerOuterIterationWithoutSerializingPayload()
    {
        const int iterations = 3;
        var capturedRequests = new List<Data<object>>();
        var transactor = new Mock<ITransactor>();
        transactor
            .Setup(instance => instance.Transact(It.IsAny<Data<object>>()))
            .Returns<Data<object>>(request =>
            {
                capturedRequests.Add(request);
                return new Tuple<DetailedData<object>, DetailedData<object>?>(
                    request.CloneDetailed(),
                    null
                );
            });
        var transaction = new Sessions.Actions.Transactions.Transaction(
            "EmptyGet",
            transactor.Object,
            0,
            new DataFilter
            {
                Body = true,
                Timestamp = true,
                MetaData = true,
            },
            new DataFilter
            {
                Body = true,
                Timestamp = true,
                MetaData = true,
            },
            null,
            false,
            null,
            iterations,
            0,
            SerializationType.Json,
            null,
            null,
            null,
            null,
            Globals.Logger,
            true
        );

        transaction.InitializeIterableSerializableSaveIterator([], []);
        var result = transaction.Act();

        Assert.Multiple(() =>
        {
            transactor.Verify(
                instance => instance.Transact(It.IsAny<Data<object>>()),
                Times.Exactly(iterations)
            );
            Assert.That(capturedRequests, Has.Count.EqualTo(iterations));
            Assert.That(
                capturedRequests,
                Has.All.Matches<Data<object>>(request =>
                    request.Body is byte[] bytes && bytes.Length == 0
                )
            );
            Assert.That(result.Input, Has.Count.EqualTo(iterations));
            Assert.That(result.InputSerializationType, Is.Null);
            Assert.That(result.Output, Is.Empty);
        });
    }

    [Test]
    public async Task Act_WithEmptyRequestAndRealHttpProtocol_SendsBodylessGetPerIteration()
    {
        const int iterations = 2;
        var port = GetFreeTcpPort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var observedRequests = new List<(string Method, bool HasEntityBody, long ContentLength)>();
        var serverTask = Task.Run(async () =>
        {
            for (var requestIndex = 0; requestIndex < iterations; requestIndex++)
            {
                var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
                observedRequests.Add(
                    (
                        context.Request.HttpMethod,
                        context.Request.HasEntityBody,
                        context.Request.ContentLength64
                    )
                );
                context.Response.StatusCode = (int)HttpStatusCode.NoContent;
                context.Response.Close();
            }
        });
        using var protocol = new HttpProtocol(
            new HttpTransactorConfig
            {
                Method = HttpMethods.Get,
                BaseAddress = "http://127.0.0.1",
                Port = port,
                Route = "/",
                Retries = 0,
            },
            Globals.Logger,
            TimeSpan.FromSeconds(5)
        );
        var transaction = new Sessions.Actions.Transactions.Transaction(
            "WireEmptyGet",
            protocol,
            0,
            new DataFilter
            {
                Body = true,
                Timestamp = true,
                MetaData = true,
            },
            new DataFilter
            {
                Body = true,
                Timestamp = true,
                MetaData = true,
            },
            null,
            false,
            null,
            iterations,
            0,
            null,
            null,
            null,
            null,
            null,
            Globals.Logger,
            true
        );

        transaction.InitializeIterableSerializableSaveIterator([], []);
        var result = transaction.Act();
        await serverTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Multiple(() =>
        {
            Assert.That(observedRequests, Has.Count.EqualTo(iterations));
            Assert.That(
                observedRequests,
                Has.All.Matches<(string Method, bool HasEntityBody, long ContentLength)>(request =>
                    request.Method == "GET" && !request.HasEntityBody && request.ContentLength == 0
                )
            );
            Assert.That(result.Input, Has.Count.EqualTo(iterations));
            Assert.That(result.InputSerializationType, Is.Null);
        });
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void Act_WithNullOrEmptySelectors_DoesNotSelectAvailableData(
        bool useEmptyNames,
        bool useEmptyPatterns
    )
    {
        var transactor = new Mock<ITransactor>();
        var transaction = new Sessions.Actions.Transactions.Transaction(
            "EmptySelectors",
            transactor.Object,
            0,
            new DataFilter
            {
                Body = true,
                Timestamp = true,
                MetaData = true,
            },
            new DataFilter
            {
                Body = true,
                Timestamp = true,
                MetaData = true,
            },
            null,
            false,
            null,
            1,
            0,
            null,
            null,
            null,
            useEmptyPatterns ? [] : null,
            useEmptyNames ? [] : null,
            Globals.Logger
        );
        var availableDataSource = new DataSource
        {
            Name = "available-source",
            DataSourceList = ImmutableList<DataSource>.Empty,
            Generator = new SingleItemGenerator(),
        };

        transaction.InitializeIterableSerializableSaveIterator([], [availableDataSource]);
        var result = transaction.Act();

        Assert.Multiple(() =>
        {
            transactor.Verify(instance => instance.Transact(It.IsAny<Data<object>>()), Times.Never);
            Assert.That(result.Input, Is.Empty);
            Assert.That(result.Output, Is.Empty);
        });
    }

    [Test]
    public async Task ActAsync_ConnectsOnce_ContinuesAfterItemFailure_AndPreservesMatchIndexes()
    {
        var inputItems = new[] { "slow", "fail", "fast" }
            .Select(body => new Data<object> { Body = body })
            .ToList();
        var asyncTransactor = new AsyncTransactorStub(async input =>
        {
            var body = (string)input.Body!;
            await Task.Delay(body == "slow" ? 40 : 5);
            if (body == "fail")
            {
                throw new TemporalActivityFailedException(
                    "activity-fail",
                    "run-fail",
                    new Exception("worker failed")
                );
            }

            return new Tuple<DetailedData<object>, DetailedData<object>?>(
                new DetailedData<object>
                {
                    Body = body,
                    MetaData = input.MetaData,
                    Timestamp = DateTime.UtcNow,
                },
                new DetailedData<object>
                {
                    Body = $"{body}-output",
                    MetaData = input.MetaData,
                    Timestamp = DateTime.UtcNow,
                }
            );
        });
        var transaction = new Sessions.Actions.Transactions.Transaction(
            "AsyncTemporal",
            asyncTransactor,
            0,
            new DataFilter { Body = true, Timestamp = true, MetaData = true },
            new DataFilter { Body = true, Timestamp = true, MetaData = true },
            null,
            false,
            2,
            1,
            0,
            null,
            null,
            ["source"],
            Globals.Logger
        );
        var failures = new ConcurrentBag<ActionFailure>();
        transaction.SetFailureSink(failures, "TestSession");

        transaction.InitializeIterableSerializableSaveIterator(
            [],
            [
                new DataSource
                {
                    Name = "source",
                    DataSourceList = ImmutableList<DataSource>.Empty,
                    Generator = new ListItemGenerator(inputItems),
                },
            ]
        );

        var result = await transaction.ActAsync();
        var failedInput = result.Input!.Single(item => Equals(item.Body, "fail"));

        Assert.Multiple(() =>
        {
            Assert.That(asyncTransactor.ConnectCount, Is.EqualTo(1));
            Assert.That(asyncTransactor.DisconnectCount, Is.EqualTo(1));
            Assert.That(asyncTransactor.Inputs, Has.Count.EqualTo(3));
            Assert.That(result.Input, Has.Count.EqualTo(3));
            Assert.That(result.Output, Has.Count.EqualTo(2));
            Assert.That(
                result.Output!.Where(item => item is not null).Select(item => item!.MetaData!.IoMatchIndex),
                Is.EquivalentTo(new[] { 0, 2 })
            );
            Assert.That(failedInput.MetaData?.Temporal?.ActivityId, Is.EqualTo("activity-fail"));
            Assert.That(failedInput.MetaData?.Temporal?.RunId, Is.EqualTo("run-fail"));
            Assert.That(failedInput.MetaData?.IoMatchIndex, Is.EqualTo(1));
            Assert.That(failures, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task ActAsync_StopsCleanlyWhenPolicyStopsTheAction()
    {
        var inputItems = new[] { "first", "second" }
            .Select(body => new Data<object> { Body = body })
            .ToList();
        var asyncTransactor = new AsyncTransactorStub(input =>
            Task.FromResult(
                new Tuple<DetailedData<object>, DetailedData<object>?>(
                    new DetailedData<object>
                    {
                        Body = input.Body,
                        Timestamp = DateTime.UtcNow,
                    },
                    null
                )
            )
        );
        var transaction = new Sessions.Actions.Transactions.Transaction(
            "AsyncTemporalPolicy",
            asyncTransactor,
            0,
            new DataFilter { Body = true, Timestamp = true, MetaData = true },
            new DataFilter { Body = true, Timestamp = true, MetaData = true },
            new CountPolicy(1),
            false,
            null,
            1,
            0,
            null,
            null,
            ["source"],
            Globals.Logger
        );
        var failures = new ConcurrentBag<ActionFailure>();
        transaction.SetFailureSink(failures, "TestSession");
        transaction.InitializeIterableSerializableSaveIterator(
            [],
            [
                new DataSource
                {
                    Name = "source",
                    DataSourceList = ImmutableList<DataSource>.Empty,
                    Generator = new ListItemGenerator(inputItems),
                },
            ]
        );

        var result = await transaction.ActAsync();

        Assert.Multiple(() =>
        {
            Assert.That(asyncTransactor.ConnectCount, Is.EqualTo(1));
            Assert.That(asyncTransactor.DisconnectCount, Is.EqualTo(1));
            Assert.That(asyncTransactor.Inputs, Has.Count.EqualTo(1));
            Assert.That(result.Input, Has.Count.EqualTo(1));
            Assert.That(result.Output, Is.Empty);
            Assert.That(failures, Is.Empty);
        });
    }

    [Test]
    public void Act_WithBinaryOutputDeserializerAndNoSpecificType_DeserializesToOriginalPayloadType()
    {
        var payload = new BinaryPayload { Value = "transaction-output" };
        var serializer = SerializerFactory.BuildSerializer(SerializationType.Binary)!;
        var transactor = new Mock<ITransactor>();
        transactor
            .Setup(instance => instance.Transact(It.IsAny<Data<object>>()))
            .Returns(
                new Tuple<DetailedData<object>, DetailedData<object>?>(
                    new DetailedData<object> { Body = "request" },
                    new DetailedData<object> { Body = serializer.Serialize(payload) }
                )
            );
        var transaction = new Sessions.Actions.Transactions.Transaction(
            "BinaryTransaction",
            transactor.Object,
            0,
            new DataFilter
            {
                Body = true,
                Timestamp = true,
                MetaData = true,
            },
            new DataFilter
            {
                Body = true,
                Timestamp = true,
                MetaData = true,
            },
            null,
            false,
            null,
            1,
            0,
            null,
            SerializationType.Binary,
            null,
            null,
            ["source-a"],
            Globals.Logger
        );
        var dataSource = new DataSource
        {
            Name = "source-a",
            DataSourceList = ImmutableList<DataSource>.Empty,
            Generator = new SingleItemGenerator(),
        };

        transaction.InitializeIterableSerializableSaveIterator([], [dataSource]);
        var actData = transaction.Act();

        var body = actData.Output!.Single()!.Body;
        Assert.Multiple(() =>
        {
            Assert.That(body, Is.TypeOf<BinaryPayload>());
            Assert.That(((BinaryPayload)body!).Value, Is.EqualTo(payload.Value));
        });
    }

    private const int TimeoutMsForWork = 10;

    private static readonly FieldInfo IterableSerializableSaveIteratorField =
        typeof(Sessions.Actions.Transactions.Transaction).GetField(
            "_iterableSerializableSaveIterator",
            BindingFlags.NonPublic | BindingFlags.Instance
        )!;

    [
        Test,
        TestCase(1, 5),
        TestCase(5, 5),
        TestCase(10, 5),
        TestCase(100, 5),
        TestCase(10, 50),
        TestCase(10, 100),
        TestCase(2, 5)
    ]
    public void TestTransact_CallTransactionWithDifferentParallelism_ExpectToTransactAllItemsInMatchingParallelism(
        int parallelism,
        int numberOfItems
    )
    {
        // arrange
        var activeThreads = 0;
        var maxActiveThreads = 0;
        var dataToTransact = Enumerable
            .Range(0, numberOfItems)
            .Select(i => new Data<object> { Body = $"item-{i}" })
            .ToArray();
        var transactor = new Mock<ITransactor>();
        transactor
            .Setup(t => t.Transact(It.IsAny<Data<object>>()))
            .Returns<Data<object>>(input =>
            {
                Interlocked.Increment(ref activeThreads);
                if (maxActiveThreads < activeThreads)
                    Interlocked.Exchange(ref maxActiveThreads, activeThreads);
                Thread.Sleep(TimeoutMsForWork);
                Interlocked.Decrement(ref activeThreads);
                return new Tuple<DetailedData<object>, DetailedData<object>?>(
                    new DetailedData<object> { Body = input.Body },
                    new DetailedData<object> { Body = input.Body }
                );
            });

        var transaction = new Sessions.Actions.Transactions.Transaction(
            "ParallelTransaction",
            transactor.Object,
            0,
            new DataFilter
            {
                Body = true,
                Timestamp = true,
                MetaData = true,
            },
            new DataFilter
            {
                Body = true,
                Timestamp = true,
                MetaData = true,
            },
            null,
            false,
            parallelism,
            1,
            0,
            null,
            null,
            null,
            [],
            [],
            Globals.Logger
        );
        var actData = new InternalCommunicationData<object>
        {
            Input = [],
            InputSerializationType = SerializationType.Json,
            Output = [],
            OutputSerializationType = SerializationType.Json,
        };
        IterableSerializableSaveIteratorField.SetValue(
            transaction,
            new IterableSerializableDataIterator(dataToTransact, null)
        );

        // act
        typeof(Sessions.Actions.Transactions.Transaction)
            .GetMethod("Transact", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(transaction, [actData]);

        // assert
        transactor.Verify(t => t.Transact(It.IsAny<Data<object>>()), Times.Exactly(numberOfItems));
        Assert.That(actData.Input!.Count, Is.EqualTo(numberOfItems));
        Assert.That(actData.Output!.Count, Is.EqualTo(numberOfItems));
        var expectedMaxConcurrency = Math.Min(numberOfItems, parallelism);
        Assert.That(maxActiveThreads, Is.InRange(1, expectedMaxConcurrency));
    }

    [Serializable]
    private sealed class BinaryPayload
    {
        public string Value { get; set; } = string.Empty;
    }

    private sealed class SingleItemGenerator : IGenerator
    {
        public Context Context { get; set; } = null!;

        public List<ValidationResult>? LoadAndValidateConfiguration(IConfiguration configuration) =>
            [];

        public IEnumerable<Data<object>> Generate(
            IImmutableList<SessionData> sessionDataList,
            IImmutableList<DataSource> dataSourceList
        )
        {
            return [new Data<object> { Body = "request" }];
        }
    }

    private sealed class ListItemGenerator(IReadOnlyList<Data<object>> items) : IGenerator
    {
        public Context Context { get; set; } = null!;

        public List<ValidationResult>? LoadAndValidateConfiguration(IConfiguration configuration) => [];

        public IEnumerable<Data<object>> Generate(
            IImmutableList<SessionData> sessionDataList,
            IImmutableList<DataSource> dataSourceList
        ) => items;
    }

    private sealed class AsyncTransactorStub(
        Func<Data<object>, Task<Tuple<DetailedData<object>, DetailedData<object>?>>> transact
    ) : IAsyncTransactor, IAsyncConnectable
    {
        public int ConnectCount { get; private set; }
        public int DisconnectCount { get; private set; }
        public List<Data<object>> Inputs { get; } = [];

        public SerializationType? GetInputCommunicationSerializationType() => null;

        public SerializationType? GetOutputCommunicationSerializationType() => null;

        public Task ConnectAsync(CancellationToken cancellationToken = default)
        {
            ConnectCount++;
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            DisconnectCount++;
            return Task.CompletedTask;
        }

        public async Task<Tuple<DetailedData<object>, DetailedData<object>?>> TransactAsync(
            Data<object> dataToSend,
            CancellationToken cancellationToken = default
        )
        {
            Inputs.Add(dataToSend);
            return await transact(dataToSend);
        }
    }

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
