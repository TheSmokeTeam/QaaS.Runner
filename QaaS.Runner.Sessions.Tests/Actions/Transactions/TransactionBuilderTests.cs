using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Moq;
using NUnit.Framework;
using QaaS.Framework.Configurations;
using QaaS.Framework.Configurations.CustomValidationAttributes;
using QaaS.Framework.Policies;
using QaaS.Framework.Protocols.ConfigurationObjects.Grpc;
using QaaS.Framework.Protocols.ConfigurationObjects.Http;
using QaaS.Framework.Protocols.ConfigurationObjects.Temporal;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Hooks.Generator;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects.RunningSessionsObjects;
using QaaS.Framework.Serialization;
using QaaS.Runner;
using QaaS.Runner.Sessions.Actions.Transactions.Builders;
using QaaS.Runner.Sessions.RuntimeOverrides;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Temporalio.Client;
using Temporalio.Converters;

namespace QaaS.Runner.Sessions.Tests.Actions.Transactions;

public class TransactionBuilderTests
{
    private InternalContext _context = null!;
    private IList<ActionFailure> _actionFailures = null!;
    private string _sessionName = null!;

    [SetUp]
    public void SetUp()
    {
        _actionFailures = new List<ActionFailure>();
        _sessionName = "TestSession";

        _context = new InternalContext
        {
            InternalRunningSessions = new RunningSessions(
                new Dictionary<string, RunningSessionData<object, object>>
                {
                    {
                        _sessionName,
                        new RunningSessionData<object, object> { Inputs = [], Outputs = [] }
                    },
                }
            ),
            Logger = new SerilogLoggerFactory(
                new LoggerConfiguration()
                    .MinimumLevel.Is(LogEventLevel.Information)
                    .WriteTo.Console()
                    .CreateLogger()
            ).CreateLogger("DefaultLogger"),
        };
    }

    [Test]
    public void Named_Should_Set_Name()
    {
        var builder = new TransactionBuilder();
        builder.Named("TestName");
        builder.AddDataSource("Source1");

        Assert.That(builder.Name, Is.EqualTo("TestName"));
    }

    [Test]
    public void AtStage_Should_Set_Stage()
    {
        var builder = new TransactionBuilder();
        builder.AtStage(5);
        builder.AddDataSource("Source1");
        builder.Named("test");

        Assert.That(builder.Stage, Is.EqualTo(5));
    }

    [Test]
    public void WithTimeout_Should_Set_TimeoutMs()
    {
        var builder = new TransactionBuilder();
        builder.WithTimeout(3000);
        builder.AddDataSource("Source1");
        builder.Named("test");

        Assert.That(builder.TimeoutMs, Is.EqualTo(3000));
    }

    [Test]
    public void FilterInputData_Should_Set_InputDataFilter()
    {
        var filter = new DataFilter();
        var builder = new TransactionBuilder();
        builder.FilterInputData(filter);
        builder.AddDataSource("Source1");
        builder.Named("test");

        Assert.That(builder.InputDataFilter, Is.SameAs(filter));
    }

    [Test]
    public void FilterOutputData_Should_Set_OutputDataFilter()
    {
        var filter = new DataFilter();
        var builder = new TransactionBuilder();
        builder.FilterOutputData(filter);
        builder.AddDataSource("Source1");
        builder.Named("test");

        Assert.That(builder.OutputDataFilter, Is.SameAs(filter));
    }

    [Test]
    public void WithDeserializer_Should_Set_OutputDeserialize()
    {
        var config = new DeserializeConfig();
        var builder = new TransactionBuilder();
        builder.WithDeserializer(config);
        builder.AddDataSource("Source1");
        builder.Named("test");

        Assert.That(builder.OutputDeserialize, Is.SameAs(config));
    }

    [Test]
    public void WithSerializer_Should_Set_InputSerialize()
    {
        var config = new SerializeConfig();
        var builder = new TransactionBuilder();
        builder.WithSerializer(config);
        builder.AddDataSource("Source1");
        builder.Named("test");

        Assert.That(builder.InputSerialize, Is.SameAs(config));
    }

    [Test]
    public void WithIterations_Should_Set_Iterations()
    {
        var builder = new TransactionBuilder();
        builder.WithIterations(10);
        builder.AddDataSource("Source1");
        builder.Named("test");

        Assert.That(builder.Iterations, Is.EqualTo(10));
    }

    [Test]
    public void AddDataSource_Should_Add_To_DataSourceNames()
    {
        var builder = new TransactionBuilder();
        builder.AddDataSource("Source1");
        builder.AddDataSource("Source2");
        builder.Named("test");

        Assert.That(builder.DataSourceNames, Is.EqualTo(new[] { "Source1", "Source2" }));
    }

    [Test]
    public void AddDataSourcePattern_Should_Add_To_DataSourceNamePatterns()
    {
        var builder = new TransactionBuilder();
        builder.AddDataSourcePattern("Pattern1");
        builder.AddDataSourcePattern("Pattern2");
        builder.Named("test");

        Assert.That(builder.DataSourcePatterns, Is.EqualTo(new[] { "Pattern1", "Pattern2" }));
    }

    [Test]
    public void WithEmptyRequest_Should_Enable_Source_Free_Request_Mode()
    {
        var builder = new TransactionBuilder();

        builder.WithEmptyRequest();

        Assert.That(builder.SendEmptyRequest, Is.True);
    }

    [Test]
    public void InLoops_Should_Set_Loop_True()
    {
        var builder = new TransactionBuilder();
        builder.InLoops();
        builder.Named("test");
        builder.AddDataSource("test");

        Assert.That(builder.Loop, Is.True);
    }

    [Test]
    public void WithSleep_Should_Set_SleepTimeMs()
    {
        var builder = new TransactionBuilder();
        builder.WithSleep(1000);
        builder.Named("test");
        builder.AddDataSource("test");

        Assert.That(builder.SleepTimeMs, Is.EqualTo(1000UL));
    }

    [Test]
    public void Configure_With_HttpTransactorConfig_Should_Set_Http()
    {
        var httpConfig = new HttpTransactorConfig();
        var builder = new TransactionBuilder();
        builder.Configure(httpConfig);
        builder.Named("test");
        builder.AddDataSource("test");

        Assert.That(builder.Http, Is.SameAs(httpConfig));
        Assert.That(builder.Grpc, Is.Null);
    }

    [Test]
    public void Configure_With_GrpcTransactorConfig_Should_Set_Grpc()
    {
        var grpcConfig = new GrpcTransactorConfig();
        var builder = new TransactionBuilder();
        builder.Configure(grpcConfig);
        builder.Named("test");
        builder.AddDataSource("test");

        Assert.That(builder.Grpc, Is.SameAs(grpcConfig));
        Assert.That(builder.Http, Is.Null);
    }

    [Test]
    public void UpdateConfiguration_WithConfigurationWithoutExistingConfiguration_ConfiguresIncomingType()
    {
        var builder = new TransactionBuilder();
        var config = new HttpTransactorConfig();

        builder.UpdateConfiguration(config);

        Assert.That(builder.Http, Is.SameAs(config));
    }

    [Test]
    public void Build_Throws_When_No_Transactor_Config()
    {
        var builder = new TransactionBuilder();
        builder.Named("Test");
        builder.AddDataSource("test");
        builder.WithTimeout(1000);

        var result = builder.Build(_context, _actionFailures, _sessionName);

        Assert.That(result, Is.Null);
        Assert.That(_sessionName, Is.Not.Empty);
    }

    [Test]
    public void Build_Throws_When_Multiple_Transactor_Configs()
    {
        var builder = new TransactionBuilder();
        builder.Named("Test");
        builder.AddDataSourcePattern("test");
        builder.WithTimeout(1000);
        builder.Configure(new HttpTransactorConfig());
        builder.Configure(new GrpcTransactorConfig()); // This overrides previous

        var result = builder.Build(_context, _actionFailures, _sessionName);

        Assert.That(result, Is.Null);
        Assert.That(_sessionName, Is.Not.Empty);
    }

    [Test]
    public void Build_Succeeds_With_Http_Config()
    {
        var builder = new TransactionBuilder();
        builder.Named("Test");
        builder.WithTimeout(1000);
        builder.AddDataSourcePattern("test");
        builder.Configure(
            new HttpTransactorConfig
            {
                Method = HttpMethods.Delete,
                BaseAddress = "https://test.com",
            }
        );

        var result = builder.Build(_context, _actionFailures, _sessionName);

        Assert.That(result, Is.Not.Null);
        Assert.That(_actionFailures, Is.Empty);
    }

    [Test]
    public void TestRequiredName_ValidateTransactionBuilder_ShouldNotBuildAndHaveFailedValidationResults()
    {
        var builder = new TransactionBuilder();

        // Should fail because Name is required but not set
        var result = builder.Build(_context, _actionFailures, _sessionName);

        Assert.That(result, Is.Null);
        Assert.That(_actionFailures, Is.Not.Empty);
    }

    [Test]
    public void Validate_WithoutSelectorsOrEmptyRequest_ShouldBeInvalid()
    {
        var builder = CreateHttpBuilder();

        Assert.That(Validate(builder), Is.Not.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Validate_EmptyRequestHttpGetWithNoUsableSelectors_ShouldBeValid(
        bool configureEmptyArrays
    )
    {
        var builder = CreateHttpBuilder().WithEmptyRequest();
        if (configureEmptyArrays)
        {
            builder.DataSourceNames = [];
            builder.DataSourcePatterns = [];
        }

        Assert.That(Validate(builder), Is.Empty);
    }

    [TestCase(HttpMethods.Post)]
    [TestCase(HttpMethods.Put)]
    [TestCase(HttpMethods.Delete)]
    public void Validate_EmptyRequestForNonGetHttpMethod_ShouldBeInvalid(HttpMethods method)
    {
        var builder = CreateHttpBuilder(method).WithEmptyRequest();

        Assert.That(Validate(builder), Is.Not.Empty);
    }

    [Test]
    public void Validate_EmptyRequestForGrpcTransaction_ShouldBeInvalid()
    {
        var builder = new TransactionBuilder()
            .Named("Test")
            .WithTimeout(1000)
            .WithEmptyRequest()
            .Configure(new GrpcTransactorConfig());

        Assert.That(Validate(builder), Is.Not.Empty);
    }

    [Test]
    public void Validate_EmptyDataSourceCollectionsWithoutEmptyRequest_IsValid()
    {
        var builder = CreateHttpBuilder();
        builder.DataSourceNames = [];
        builder.DataSourcePatterns = [];

        Assert.That(Validate(builder), Is.Empty);
    }

    [TestCase(0, 0, false)]
    [TestCase(0, 1, true)]
    [TestCase(0, 2, true)]
    [TestCase(1, 0, true)]
    [TestCase(1, 1, true)]
    [TestCase(1, 2, true)]
    [TestCase(2, 0, true)]
    [TestCase(2, 1, true)]
    [TestCase(2, 2, true)]
    public void Validate_DataSourceSelectorCombinations_MatchExpectedValidity(
        int dataSourceNamesState,
        int dataSourcePatternsState,
        bool expectedValid
    )
    {
        static string[]? SelectorFor(int state) =>
            state switch
            {
                0 => null,
                1 => [],
                2 => ["source"],
                _ => throw new ArgumentOutOfRangeException(nameof(state)),
            };

        var builder = CreateHttpBuilder();
        builder.DataSourceNames = SelectorFor(dataSourceNamesState);
        builder.DataSourcePatterns = SelectorFor(dataSourcePatternsState);

        Assert.That(Validate(builder).Count == 0, Is.EqualTo(expectedValid));
    }

    [TestCase(nameof(TransactionBuilder.DataSourceNames))]
    [TestCase(nameof(TransactionBuilder.DataSourcePatterns))]
    public void ValidateProperty_RequiredIfAnyMetadata_IsConditionalOnEmptyRequest(
        string propertyName
    )
    {
        var builder = CreateHttpBuilder();
        var property = typeof(TransactionBuilder).GetProperty(propertyName)!;
        var validationResults = new List<ValidationResult>();
        var validationContext = new ValidationContext(builder) { MemberName = propertyName };

        var isValidWithoutEmptyRequest = Validator.TryValidateProperty(
            null,
            validationContext,
            validationResults
        );
        builder.WithEmptyRequest();
        validationResults.Clear();
        var isValidWithEmptyRequest = Validator.TryValidateProperty(
            null,
            validationContext,
            validationResults
        );

        Assert.Multiple(() =>
        {
            Assert.That(isValidWithoutEmptyRequest, Is.False);
            Assert.That(isValidWithEmptyRequest, Is.True);
            Assert.That(
                property
                    .GetCustomAttributes(false)
                    .Count(attribute => attribute.GetType() == typeof(RequiredIfAnyAttribute)),
                Is.EqualTo(1)
            );
            Assert.That(
                property.GetMethod!.IsDefined(typeof(CompilerGeneratedAttribute), false),
                Is.True
            );
            Assert.That(builder.DataSourceNames, Is.Empty);
            Assert.That(builder.DataSourcePatterns, Is.Empty);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Validate_PublicFluentRemovalToEmptySelector_IsValid(bool usePattern)
    {
        var builder = CreateHttpBuilder();
        if (usePattern)
            builder.AddDataSourcePattern("source-.*").RemoveDataSourcePattern("source-.*");
        else
            builder.AddDataSource("source").RemoveDataSource("source");

        Assert.That(Validate(builder), Is.Empty);
    }

    [Test]
    public void Validate_DataSourceMode_DoesNotApplyEmptyRequestProtocolOrSerializerRestrictions()
    {
        var builder = CreateHttpBuilder(HttpMethods.Post)
            .AddDataSource("source")
            .WithSerializer(new SerializeConfig { Serializer = SerializationType.Json });

        Assert.That(Validate(builder), Is.Empty);
    }

    [Test]
    public void Clone_PreservesEmptyRequestMode()
    {
        var builder = CreateHttpBuilder().WithEmptyRequest();

        var clone = builder.Clone();

        Assert.Multiple(() =>
        {
            Assert.That(clone, Is.Not.SameAs(builder));
            Assert.That(clone.SendEmptyRequest, Is.True);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Validate_EmptyRequestWithNonEmptySelector_ShouldBeInvalid(bool usePattern)
    {
        var builder = CreateHttpBuilder().WithEmptyRequest();
        if (usePattern)
            builder.AddDataSourcePattern("payload-.*");
        else
            builder.AddDataSource("payload");

        Assert.That(Validate(builder), Is.Not.Empty);
    }

    [Test]
    public void Validate_EmptyRequestWithInputSerializer_ShouldBeInvalid()
    {
        var builder = CreateHttpBuilder().WithEmptyRequest().WithSerializer(new SerializeConfig());

        var validationResults = Validate(builder);

        Assert.That(
            validationResults,
            Has.Some.Matches<ValidationResult>(result =>
                result.MemberNames.Contains(nameof(TransactionBuilder.InputSerialize))
            )
        );
    }

    [Test]
    public void Validate_EmptyRequestWithMultipleProtocols_ShouldBeInvalid()
    {
        var builder = CreateHttpBuilder().WithEmptyRequest();
        builder.Grpc = new GrpcTransactorConfig();

        Assert.That(Validate(builder), Is.Not.Empty);
    }

    [Test]
    public void Default_Values_Are_Set()
    {
        var builder = new TransactionBuilder();

        Assert.That(builder.Iterations, Is.EqualTo(1));
        Assert.That(builder.Loop, Is.False);
        Assert.That(builder.SleepTimeMs, Is.EqualTo(0UL));
        Assert.That(builder.Stage, Is.EqualTo(2));
        Assert.That(builder.InputDataFilter, Is.Not.Null);
        Assert.That(builder.OutputDataFilter, Is.Not.Null);
        Assert.That(builder.Policies, Is.Empty);
        Assert.That(builder.InputSerialize, Is.Null);
        Assert.That(builder.OutputDeserialize, Is.Null);
        Assert.That(builder.SendEmptyRequest, Is.False);
        Assert.That(builder.Http, Is.Null);
        Assert.That(builder.Grpc, Is.Null);
    }

    [Test]
    public void BuildWithMissingPropertiesException_FormatsMessageWithMissingPropertyName()
    {
        var exception = new BuildWithMissingPropertiesException("transactor");

        Assert.That(exception.Message, Does.Contain("no transactor set"));
    }

    [Test]
    public void UpdatePolicyAt_WithInvalidIndex_ThrowsArgumentOutOfRangeException()
    {
        var builder = new TransactionBuilder();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            builder.UpdatePolicyAt(0, new PolicyBuilder())
        );
    }

    [Test]
    public void RemovePolicyAt_WithInvalidIndex_ThrowsArgumentOutOfRangeException()
    {
        var builder = new TransactionBuilder();

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.RemovePolicyAt(0));
    }

    [Test]
    public void AddPolicy_WhenPoliciesIsNull_InitializesCollectionAndAddsPolicy()
    {
        var builder = new TransactionBuilder { Policies = null! };
        var policy = new PolicyBuilder();

        builder.AddPolicy(policy);

        Assert.That(builder.Policies, Has.Length.EqualTo(1));
        Assert.That(builder.Policies[0], Is.SameAs(policy));
    }

    [Test]
    public void UpdateDataSource_WhenCollectionIsNull_DoesNothing()
    {
        var builder = new TransactionBuilder();

        Assert.DoesNotThrow(() => builder.UpdateDataSource("a", "b"));
        Assert.That(builder.DataSourceNames, Is.Null);
    }

    [Test]
    public void UpdateDataSourcePattern_WhenCollectionIsNull_DoesNothing()
    {
        var builder = new TransactionBuilder();

        Assert.DoesNotThrow(() => builder.UpdateDataSourcePattern("a", "b"));
        Assert.That(builder.DataSourcePatterns, Is.Null);
    }

    [Test]
    public void Build_WithMultipleTransactorConfigsConfigured_ReturnsNullAndAddsActionFailure()
    {
        var builder = new TransactionBuilder()
            .Named("transaction-conflict")
            .WithTimeout(1000)
            .AddDataSource("source-a");

        typeof(TransactionBuilder)
            .GetProperty(
                "Http",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            )!
            .SetValue(
                builder,
                new HttpTransactorConfig
                {
                    Method = HttpMethods.Get,
                    BaseAddress = "https://test.com",
                }
            );
        typeof(TransactionBuilder)
            .GetProperty(
                "Grpc",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            )!
            .SetValue(builder, new GrpcTransactorConfig());

        var result = builder.Build(_context, _actionFailures, _sessionName);

        Assert.That(result, Is.Null);
        Assert.That(_actionFailures, Is.Not.Empty);
    }

    [Test]
    public void TemporalConfiguration_ClonesNestedStorageAndSwitchesProtocols()
    {
        var builder = CreateHttpBuilder()
            .Configure(CreateTemporalConfig() with { S3 = new() { StorageBucket = "original" } })
            .AddDataSource("requests");
        var clone = builder.Clone().UpdateConfiguration(new { TaskQueue = "changed" });
        clone.Temporal!.S3!.StorageBucket = "clone";
        Assert.Multiple(() =>
        {
            Assert.That(builder.Http, Is.Null);
            Assert.That(builder.Temporal!.TaskQueue, Is.EqualTo("queue"));
            Assert.That(builder.Temporal.S3!.StorageBucket, Is.EqualTo("original"));
            Assert.That(clone.Temporal.TaskQueue, Is.EqualTo("changed"));
            Assert.That(clone.Temporal.ActivityName, Is.EqualTo("Echo"));
        });
        clone.Configure(new GrpcTransactorConfig());
        Assert.That(clone.Temporal, Is.Null);
        Assert.That(clone.Grpc, Is.Not.Null);
    }

    [TestCase("InputSerialize")]
    [TestCase("OutputDeserialize")]
    [TestCase("TimeoutMs")]
    [TestCase("SendEmptyRequest")]
    [TestCase("Http")]
    [TestCase("Grpc")]
    public void TemporalConfiguration_RejectsIncompatibleOptions(string option)
    {
        var builder = new TransactionBuilder()
            .Named("echo")
            .WithTimeout(1000)
            .AddDataSource("input")
            .Configure(CreateTemporalConfig());
        switch (option)
        {
            case "InputSerialize":
                builder.WithSerializer(new());
                break;
            case "OutputDeserialize":
                builder.WithDeserializer(new());
                break;
            case "TimeoutMs":
                builder.WithTimeout(0);
                break;
            case "SendEmptyRequest":
                builder.WithEmptyRequest();
                break;
            case "Http":
                builder.Http = new HttpTransactorConfig();
                break;
            case "Grpc":
                builder.Grpc = new GrpcTransactorConfig();
                break;
        }
        Assert.That(Validate(builder), Is.Not.Empty);
        Assert.That(builder.Build(_context, _actionFailures, _sessionName), Is.Null);
        Assert.That(_actionFailures, Is.Not.Empty);
    }

    [Test]
    public void InjectedHttpTransactor_RemainsCallerOwnedAndKeepsPerIterationIndexes()
    {
        var supplied = new Mock<ITransactor>();
        var disposable = supplied.As<IDisposable>();
        var sent = new DetailedData<object>
        {
            MetaData = new() { Temporal = new("previous", "run") },
        };
        supplied
            .Setup(t => t.Transact(It.IsAny<Data<object>>()))
            .Returns(new Tuple<DetailedData<object>, DetailedData<object>?>(sent, sent));
        _context.SetSessionActionOverrides(
            new SessionActionOverrides { Transaction = _ => supplied.Object }
        );
        var builder = CreateHttpBuilder().WithEmptyRequest().WithIterations(2);
        using (var action = builder.Build(_context, _actionFailures, _sessionName))
        {
            Assert.That(action, Is.Not.Null);
            action!.InitializeIterableSerializableSaveIterator([], []);
            var result = action.Act();
            Assert.That(
                result.Input!.Select(item => item.MetaData!.IoMatchIndex),
                Is.EqualTo(new int?[] { 0, 0 })
            );
        }
        Assert.That(
            builder.WithParallelism(0).Build(_context, _actionFailures, _sessionName),
            Is.Null
        );
        disposable.Verify(t => t.Dispose(), Times.Never);
    }

    [Test]
    public async Task TemporalTransaction_PairsOutOfOrderResultsAcrossIterations(
        [Values] bool streamInputs,
        [Values] bool configured,
        [Values] bool asyncRequests
    )
    {
        var config = CreateTemporalConfig() with
        {
            ConfigurationDataSource = configured ? "settings" : null,
        };
        var client = new Mock<ITemporalClient>(MockBehavior.Strict);
        Func<TemporalClientConnectOptions, ITemporalClient> createClient = _ => client.Object;
        using var protocol = (TemporalProtocol)
            Activator.CreateInstance(
                typeof(TemporalProtocol),
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                [config, _context.Logger, TimeSpan.FromSeconds(5), createClient],
                null
            )!;
        _context.SetSessionActionOverrides(
            new SessionActionOverrides { Transaction = _ => protocol }
        );
        using var action = new TransactionBuilder()
            .Named("echo")
            .WithTimeout(5000)
            .Configure(config)
            .AddDataSourcePattern(configured ? ".*" : "^requests$")
            .WithParallelism(2)
            .WithStreamingInputs(streamInputs)
            .WithAsyncRequests(asyncRequests)
            .WithIterations(2)
            .Build(_context, _actionFailures, _sessionName)!;
        Assert.That(_actionFailures, Is.Empty);
        action.ExportRunningCommunicationData(_context, _sessionName);
        var recorded = _context
            .InternalRunningSessions.GetSessionByName(_sessionName)
            .Outputs!.Single()
            .Queue;
        var slowCalls = 0;
        client
            .Setup(c =>
                c.StartActivityAsync(
                    "Echo",
                    It.IsAny<IReadOnlyCollection<object?>>(),
                    It.IsAny<StartActivityOptions>()
                )
            )
            .Returns<string, IReadOnlyCollection<object?>, StartActivityOptions>(
                (_, args, options) =>
                {
                    var body = (string)args.First()!;
                    Assert.That(
                        args,
                        Is.EqualTo(configured ? new[] { body, "shared" } : new[] { body })
                    );
                    var handle = new Mock<ActivityHandle>(
                        client.Object,
                        options.Id!,
                        "run-" + options.Id
                    );
                    handle
                        .Setup(h => h.GetResultAsync<IRawValue?>(It.IsAny<RpcOptions>()))
                        .Returns(
                            async (RpcOptions rpc) =>
                            {
                                if (body == "slow")
                                {
                                    var fastIndex = 2 * Interlocked.Increment(ref slowCalls) - 1;
                                    while (
                                        !recorded.Any(item =>
                                            item?.MetaData?.IoMatchIndex == fastIndex
                                        )
                                    )
                                        await Task.Delay(1, rpc.CancellationToken!.Value);
                                }
                                return DataConverter.Default.PayloadConverter.ToRawValue(
                                    "result:" + body
                                );
                            }
                        );
                    return Task.FromResult(handle.Object);
                }
            );
        var settings = Requests("shared") with { Name = "settings", Lazy = true };
        var requests = Requests("slow", "fast");
        var initial = new SessionData();
        var history = new List<SessionData?> { null, initial };
        action.InitializeIterableSerializableSaveIterator(history, [requests, settings]);
        history.Clear();
        // Framework 1.9.1 supports configuration but only exposes synchronous transactions.
        if (asyncRequests && typeof(TemporalProtocol).GetMethod("TransactAsync") == null)
        {
            Assert.ThrowsAsync<NotSupportedException>(() => action.ActAsync());
            client.VerifyNoOtherCalls();
            return;
        }
        var result = asyncRequests ? await action.ActAsync() : action.Act();
        Mock.Get(settings.Generator)
            .Verify(
                g =>
                    g.Generate(
                        It.IsAny<IImmutableList<SessionData>>(),
                        It.IsAny<IImmutableList<DataSource>>()
                    ),
                configured ? Times.Once() : Times.Never()
            );
        foreach (var source in configured ? new[] { settings, requests } : new[] { requests })
            Mock.Get(source.Generator)
                .Verify(g =>
                    g.Generate(
                        It.Is<IImmutableList<SessionData>>(seen =>
                            seen.Count == 1 && seen[0] == initial
                        ),
                        It.IsAny<IImmutableList<DataSource>>()
                    )
                );
        var inputs = result.Input!.OrderBy(i => i.MetaData!.IoMatchIndex).ToArray();
        Assert.That(
            inputs.Select(i => i.Body),
            Is.EqualTo(new[] { "slow", "fast", "slow", "fast" })
        );
        Assert.That(
            inputs.Select(i => i.MetaData!.Temporal!.ActivityId).Distinct().Count(),
            Is.EqualTo(4)
        );
        Assert.That(
            result.Output!.Select(o => o!.MetaData!.IoMatchIndex),
            Is.EqualTo(new[] { 1, 0, 3, 2 })
        );
        foreach (var output in result.Output!)
        {
            var input = inputs[output!.MetaData!.IoMatchIndex!.Value];
            Assert.That(output.Body, Is.EqualTo("result:" + input.Body));
            Assert.That(input.MetaData!.Temporal, Is.EqualTo(output.MetaData.Temporal));
            Assert.That(
                output.MetaData.Temporal!.RunId,
                Is.EqualTo("run-" + output.MetaData.Temporal.ActivityId)
            );
            Assert.That(input.Timestamp, Is.Not.Null);
            Assert.That(output.Timestamp, Is.GreaterThanOrEqualTo(input.Timestamp!.Value));
        }
    }

    [TestCase("missing")]
    [TestCase("ambiguous")]
    [TestCase("empty")]
    [TestCase("multiple")]
    [TestCase("only")]
    public void TemporalConfiguration_RejectsInvalidSourceBeforeDispatch(string scenario)
    {
        var settings = Requests("shared") with { Name = "settings" };
        var sources = new List<DataSource> { Requests("input") };
        if (scenario != "missing")
            sources.Add(
                scenario switch
                {
                    "empty" => Requests() with { Name = "settings" },
                    "multiple" => Requests("a", "b") with { Name = "settings" },
                    _ => settings,
                }
            );
        if (scenario == "ambiguous")
            sources.Add(settings with { });
        using var action = new TransactionBuilder()
            .Named("configured")
            .WithTimeout(5000)
            .Configure(CreateTemporalConfig() with { ConfigurationDataSource = "settings" })
            .AddDataSource(scenario == "only" ? "settings" : "requests")
            .Build(_context, _actionFailures, _sessionName)!;
        Assert.That(_actionFailures, Is.Empty);
        Assert.That(
            () => action.InitializeIterableSerializableSaveIterator([], sources),
            Throws.InvalidOperationException.With.Message.Contains("settings")
        );
    }

    [Test]
    public void NativeTemporalTransaction_DisposesItsFactoryCreatedProtocol()
    {
        var builder = new TransactionBuilder()
            .Named("echo")
            .WithTimeout(500)
            .AddDataSource("requests")
            .Configure(CreateTemporalConfig());
        using var action = builder.Build(_context, _actionFailures, _sessionName)!;
        Assert.That(_actionFailures, Is.Empty);
        action.InitializeIterableSerializableSaveIterator([], [Requests("request")]);
        action.Dispose();
        Assert.Throws<ObjectDisposedException>(() => action.Act());

        builder.WithParallelism(0);
        Assert.That(builder.Build(_context, _actionFailures, _sessionName), Is.Null);
        Assert.That(_actionFailures, Has.Count.EqualTo(1));
    }

    [Test]
    public void TemporalBuilder_RequiresAProtocolBeforeAnObjectPatchAndADataSourceBeforeBuild()
    {
        var builder = new TransactionBuilder().Named("echo").WithTimeout(500);
        Assert.That(
            () => builder.UpdateConfiguration(new { TaskQueue = "unit" }),
            Throws.InvalidOperationException.With.Message.Contains("configuration is not set")
        );
        builder.Configure(CreateTemporalConfig());
        Assert.That(builder.Build(_context, _actionFailures, _sessionName), Is.Null);
        Assert.That(
            _actionFailures.Single().Reason.Message,
            Does.Contain(nameof(TransactionBuilder.DataSourceNames))
        );
        Assert.That(builder.RemoveDataSourceAt(0).RemoveDataSourcePatternAt(0), Is.SameAs(builder));
        builder.AddDataSource("requests").AddDataSourcePattern("request.*");
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.RemoveDataSourceAt(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.RemoveDataSourcePatternAt(-1));
    }

    // Temporal execution metadata belongs to the captured snapshot. Logging it
    // must not invoke a generator's custom record copy constructor.
    private sealed record GeneratedRequest : Data<object>
    {
        public GeneratedRequest(string body) => Body = body;

        private GeneratedRequest(GeneratedRequest original)
            : base(original) =>
            throw new InvalidOperationException("Unexpected copy of the generator's request.");
    }

    private static DataSource Requests(params string[] bodies)
    {
        var generator = new Mock<IGenerator>();
        generator
            .Setup(g =>
                g.Generate(
                    It.IsAny<IImmutableList<SessionData>>(),
                    It.IsAny<IImmutableList<DataSource>>()
                )
            )
            .Returns(bodies.Select(body => (Data<object>)new GeneratedRequest(body)));
        return new DataSource
        {
            Name = "requests",
            DataSourceList = [],
            Generator = generator.Object,
        };
    }

    [Test]
    public void UpdateConfiguration_CanSwitchFromTemporalToHttpWithTypedOutput()
    {
        var builder = CreateHttpBuilder()
            .Configure(new TemporalTransactorConfig())
            .UpdateConfiguration(
                new HttpTransactorConfig
                {
                    Method = HttpMethods.Get,
                    BaseAddress = "http://localhost",
                }
            )
            .WithEmptyRequest()
            .WithDeserializer(
                new DeserializeConfig { Deserializer = SerializationType.Json }.UpdateConfiguration(
                    new
                    {
                        SpecificType = new
                        {
                            AssemblyName = typeof(string).Assembly.GetName().Name,
                            TypeFullName = typeof(string).FullName,
                        },
                    }
                )
            );
        using var action = builder.Build(_context, _actionFailures, _sessionName);
        Assert.That(builder.Temporal, Is.Null);
        Assert.That(builder.Http, Is.Not.Null);
        Assert.That(_actionFailures, Is.Empty);
        Assert.That(action, Is.Not.Null);
    }

    [Test]
    public void RemovingUnconfiguredSelectorsAndUpdatingMissingPoliciesHonorsCollectionContracts()
    {
        var builder = new TransactionBuilder { Policies = null! };
        Assert.That(builder.RemoveDataSource("missing").DataSourceNames, Is.Null);
        Assert.That(builder.RemoveDataSourcePattern("missing").DataSourcePatterns, Is.Null);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            builder.UpdatePolicyAt(0, new PolicyBuilder())
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.RemovePolicyAt(0));
    }

    private static List<ValidationResult> Validate(TransactionBuilder builder)
    {
        var validationResults = new List<ValidationResult>();
        Validator.TryValidateObject(
            builder,
            new ValidationContext(builder),
            validationResults,
            true
        );
        return validationResults;
    }

    private static TemporalTransactorConfig CreateTemporalConfig() =>
        new()
        {
            TargetHost = "localhost:7233",
            Namespace = "default",
            TaskQueue = "queue",
            ActivityName = "Echo",
            ScheduleToCloseTimeoutMs = 5000,
        };

    private static TransactionBuilder CreateHttpBuilder(HttpMethods method = HttpMethods.Get)
    {
        return new TransactionBuilder()
            .Named("Test")
            .WithTimeout(1000)
            .Configure(
                new HttpTransactorConfig { Method = method, BaseAddress = "https://test.com" }
            );
    }
}
