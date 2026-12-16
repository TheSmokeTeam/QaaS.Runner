using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using QaaS.Framework.Configurations;
using QaaS.Framework.Configurations.CustomValidationAttributes;
using QaaS.Framework.Infrastructure;
using QaaS.Framework.Policies;
using QaaS.Framework.Protocols.ConfigurationObjects;
using QaaS.Framework.Protocols.ConfigurationObjects.Grpc;
using QaaS.Framework.Protocols.ConfigurationObjects.Http;
using QaaS.Framework.Protocols.ConfigurationObjects.Temporal;
using QaaS.Framework.Protocols.Protocols.Factories;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Framework.Serialization;
using QaaS.Runner.Sessions.ConfigurationObjects;
using QaaS.Runner.Sessions.Extensions;
using QaaS.Runner.Sessions.RuntimeOverrides;
using Parallel = QaaS.Runner.Sessions.ConfigurationObjects.Parallel;

namespace QaaS.Runner.Sessions.Actions.Transactions.Builders;

public partial class TransactionBuilder : ICloneable<TransactionBuilder>
{
    // Empty-request mode exposes empty data-source selectors to RequiredIfAny validation.
    private string[]? _dataSourceNames;
    private string[]? _dataSourcePatterns;

    public TransactionBuilder Clone() => BuilderCloner.DeepClone(this);

    [Required]
    [Description(
        "The communication action's name which acts as a unique identifier,"
            + " used as the name of the communication action's produced input/output"
    )]
    public string? Name { get; internal set; }

    /// <summary>
    /// Limits the request and response pairs retained for live readers, session history, storage and assertions.
    /// </summary>
    [Range(0, int.MaxValue)]
    [Description(
        "Keep up to this many completed request and response pairs across the entire action. "
            + "Omit to keep all records. Zero keeps none. I/O, deserialization and policies still run."
    )]
    public int? CaptureLimit { get; internal set; }

    [RequiredIfAny(nameof(DataSourcePatterns), [null])]
    [Description(
        "The name of the data sources to publish the data of"
            + " in the order their data will be published"
    )]
    public string[]? DataSourceNames
    {
        [CompilerGenerated]
        get => SendEmptyRequest ? _dataSourceNames ?? [] : _dataSourceNames;
        internal set => _dataSourceNames = value;
    }

    [RequiredIfAny(nameof(DataSourceNames), [null])]
    [Description("Patterns of the names of data sources to publish the data of off")]
    public string[]? DataSourcePatterns
    {
        [CompilerGenerated]
        get => SendEmptyRequest ? _dataSourcePatterns ?? [] : _dataSourcePatterns;
        internal set => _dataSourcePatterns = value;
    }

    /// <summary>
    /// Gets whether this transaction sends a bodyless HTTP GET without reading from a data source.
    /// </summary>
    /// <remarks>
    /// When enabled, the transaction sends exactly one request per iteration. This option is valid only for HTTP GET,
    /// cannot be combined with non-empty data-source selectors, and does not support input serialization.
    /// </remarks>
    [Description(
        "Whether to send one bodyless HTTP GET per iteration without reading from a data source"
    )]
    [DefaultValue(false)]
    public bool SendEmptyRequest { get; internal set; }

    [Description("How much iterations of the publishing action to execute")]
    [DefaultValue(1)]
    [Range(1, int.MaxValue)]
    public int Iterations { get; internal set; } = 1;

    [Description("Whether to publish in loop")]
    [DefaultValue(false)]
    public bool Loop { get; internal set; }

    [Description(
        "Optional worker limit for this transaction. Omit for sequential execution. Workers share the transactor, and completion order is not guaranteed."
    )]
    public Parallel? Parallel { get; internal set; }

    /// <summary>
    /// Streams requests through the configured workers and pairs each response with the current input.
    /// </summary>
    /// <remarks>
    /// By default parallel transactions prepare the entire iteration before sending. When streaming,
    /// a later generator or serialization failure can occur after earlier requests have been sent.
    /// </remarks>
    [Description(
        "Stream requests without preparing the entire parallel iteration. Earlier requests can be sent "
            + "before a later input fails."
    )]
    [DefaultValue(false)]
    public bool StreamInputs { get; internal set; }

    /// <summary>
    /// Await network requests instead of blocking a worker for each outstanding call.
    /// </summary>
    /// <remarks>
    /// Requires a transactor with a public TransactAsync method. The configured
    /// parallelism still bounds outstanding requests. Input preparation is controlled
    /// separately by <see cref="StreamInputs"/>.
    /// </remarks>
    [Description(
        "Await HTTP, unary gRPC or Temporal calls. Requires an async-capable transactor. "
            + "Parallel.Parallelism still limits concurrent requests."
    )]
    [DefaultValue(false)]
    public bool AsyncRequests { get; internal set; }

    [
        Range(ulong.MinValue, ulong.MaxValue),
        Description("The time to sleep in milliseconds in between iterations"),
        DefaultValue(0)
    ]
    public ulong SleepTimeMs { get; internal set; } = 0;

    [Required]
    [Description(
        "the consumption timeout in milliseconds (timeout is the time to wait for a response after sending a request)"
    )]
    public int? TimeoutMs { get; internal set; }

    [Description("How to filter the properties of each returned sent (input) data")]
    public DataFilter InputDataFilter { get; internal set; } = new();

    [Description("How to filter the properties of each returned received (output) data")]
    public DataFilter OutputDataFilter { get; internal set; } = new();

    [Description("The stage in which the Transaction runs at")]
    [DefaultValue((int)OrderedActions.Transactions)]
    public int Stage { get; internal set; } = (int)OrderedActions.Transactions;

    [Description("List of policies to use when communicating with this action's protocol")]
    public PolicyBuilder[] Policies { get; internal set; } = [];

    [Description("The serializer to use to serialize the sent data")]
    [DefaultValue(null)]
    public SerializeConfig? InputSerialize { get; internal set; }

    [Description("The deserializer to use to deserialize the received data")]
    [DefaultValue(null)]
    public DeserializeConfig? OutputDeserialize { get; internal set; }

    [Description("Sends an http request")]
    internal HttpTransactorConfig? Http { get; set; }

    [Description("Invokes a Grpc Method")]
    internal GrpcTransactorConfig? Grpc { get; set; }

    /// <summary>Configures the standalone activity invoked for each selected input.</summary>
    [Description(
        "Starts one named standalone Temporal activity per input and waits for its decoded result"
    )]
    internal TemporalTransactorConfig? Temporal { get; set; }

    /// <summary>
    /// Sets the name used for the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder Named(string name)
    {
        Name = name;
        return this;
    }

    /// <summary>
    /// Sets the stage used by the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder AtStage(int stage)
    {
        Stage = stage;
        return this;
    }

    /// <summary>
    /// Configures timeout on the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder WithTimeout(int timeoutMs)
    {
        TimeoutMs = timeoutMs;
        return this;
    }

    /// <summary>
    /// Sets the input data filter used by the transaction.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder FilterInputData(DataFilter dataFilter)
    {
        InputDataFilter = dataFilter;
        return this;
    }

    /// <summary>
    /// Sets the output data filter used by the transaction.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder FilterOutputData(DataFilter dataFilter)
    {
        OutputDataFilter = dataFilter;
        return this;
    }

    /// <summary>
    /// Sets the deserializer configuration used by the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder WithDeserializer(DeserializeConfig deserializeConfig)
    {
        OutputDeserialize = deserializeConfig;
        return this;
    }

    /// <summary>
    /// Sets the serializer configuration used by the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder WithSerializer(SerializeConfig serializeConfig)
    {
        InputSerialize = serializeConfig;
        return this;
    }

    /// <summary>
    /// Sets how many iterations the transaction should execute.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder WithIterations(int iterations)
    {
        Iterations = iterations;
        return this;
    }

    /// <summary>
    /// Adds the supplied data source to the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder AddDataSource(string dataSourceName)
    {
        var dataSourceNamesList = DataSourceNames?.ToList() ?? [];
        dataSourceNamesList.Add(dataSourceName);
        DataSourceNames = dataSourceNamesList.ToArray();
        return this;
    }

    /// <summary>
    /// Adds the supplied data source pattern to the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder AddDataSourcePattern(string dataSourcePattern)
    {
        var dataSourcePatternsList = DataSourcePatterns?.ToList() ?? [];
        dataSourcePatternsList.Add(dataSourcePattern);
        DataSourcePatterns = dataSourcePatternsList.ToArray();
        return this;
    }

    /// <summary>
    /// Configures the transaction to send one bodyless HTTP GET per iteration without reading from a data source.
    /// </summary>
    /// <remarks>
    /// Configure an HTTP GET before building the transaction. Non-empty data-source selectors and input serialization
    /// are mutually exclusive with this mode.
    /// </remarks>
    /// <qaas-docs group="Transactions" subgroup="Configuration" />
    public TransactionBuilder WithEmptyRequest()
    {
        SendEmptyRequest = true;
        return this;
    }

    /// <summary>
    /// Marks the transaction to execute continuously in loop mode.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder InLoops()
    {
        Loop = true;
        return this;
    }

    /// <summary>
    /// Keeps at most <paramref name="limit"/> completed request and response pairs for this action.
    /// </summary>
    /// <remarks>
    /// A null limit keeps all records. A zero limit runs the action without retaining its records.
    /// Any live readers, subsequent actions, storage and assertions see only the captured records.
    /// Parallel workers can finish in any order.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder WithCaptureLimit(int? limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit.GetValueOrDefault());
        CaptureLimit = limit;
        return this;
    }

    /// <summary>
    /// Configures whether the transaction streams requests. See <see cref="StreamInputs"/>.
    /// </summary>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder WithStreamingInputs(bool enabled = true)
    {
        StreamInputs = enabled;
        return this;
    }

    /// <summary>Configure asynchronous transport I/O. See <see cref="AsyncRequests"/>.</summary>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder WithAsyncRequests(bool enabled = true)
    {
        AsyncRequests = enabled;
        return this;
    }

    /// <summary>
    /// Sets the maximum concurrent workers for this transaction action.
    /// </summary>
    /// <remarks>
    /// The value must be at least one. Each worker executes one request/response operation on
    /// the shared transactor. Omitting this setting runs sequentially. Parallel input is
    /// materialized before execution unless <see cref="StreamInputs"/> is enabled.
    /// Use <see cref="CaptureLimit"/> to limit retained records.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder WithParallelism(int parallelism)
    {
        Parallel = new Parallel { Parallelism = parallelism };
        return this;
    }

    /// <summary>
    /// Sets the delay applied between transaction iterations.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder WithSleep(ulong sleepTimeMs)
    {
        SleepTimeMs = sleepTimeMs;
        return this;
    }

    /// <summary>
    /// Adds the supplied policy to the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder AddPolicy(PolicyBuilder policy)
    {
        var policies = (Policies ?? []).ToList();
        policies.Add(policy);
        Policies = policies.ToArray();
        return this;
    }

    /// <summary>
    /// Updates the configured policy at the specified index on the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder UpdatePolicyAt(int index, PolicyBuilder policy)
    {
        var policies = Policies ?? [];
        if (index < 0 || index >= policies.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        policies[index] = policy;
        Policies = policies;
        return this;
    }

    /// <summary>
    /// Removes the configured policy at the specified index from the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder RemovePolicyAt(int index)
    {
        var policies = Policies ?? [];
        if (index < 0 || index >= policies.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        Policies = policies.Where((_, i) => i != index).ToArray();
        return this;
    }

    /// <summary>
    /// Updates the configured data source stored on the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder UpdateDataSource(string existingValue, string newValue)
    {
        if (DataSourceNames == null)
        {
            return this;
        }

        var index = Array.IndexOf(DataSourceNames, existingValue);
        if (index >= 0)
        {
            DataSourceNames[index] = newValue;
        }

        return this;
    }

    /// <summary>
    /// Removes the configured data source from the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder RemoveDataSource(string dataSourceName)
    {
        DataSourceNames = DataSourceNames?.Where(value => value != dataSourceName).ToArray();
        return this;
    }

    /// <summary>
    /// Removes the configured data source at the specified index from the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder RemoveDataSourceAt(int index)
    {
        if (DataSourceNames == null)
        {
            return this;
        }

        if (index < 0 || index >= DataSourceNames.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        DataSourceNames = DataSourceNames.Where((_, i) => i != index).ToArray();
        return this;
    }

    /// <summary>
    /// Updates the configured data source pattern stored on the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder UpdateDataSourcePattern(string existingValue, string newValue)
    {
        if (DataSourcePatterns == null)
        {
            return this;
        }

        var index = Array.IndexOf(DataSourcePatterns, existingValue);
        if (index >= 0)
        {
            DataSourcePatterns[index] = newValue;
        }

        return this;
    }

    /// <summary>
    /// Removes the configured data source pattern from the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder RemoveDataSourcePattern(string dataSourcePattern)
    {
        DataSourcePatterns = DataSourcePatterns
            ?.Where(value => value != dataSourcePattern)
            .ToArray();
        return this;
    }

    /// <summary>
    /// Removes the configured data source pattern at the specified index from the current Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder RemoveDataSourcePatternAt(int index)
    {
        if (DataSourcePatterns == null)
        {
            return this;
        }

        if (index < 0 || index >= DataSourcePatterns.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        DataSourcePatterns = DataSourcePatterns.Where((_, i) => i != index).ToArray();
        return this;
    }

    /// <summary>
    /// Updates the configuration currently stored on the Runner transaction builder instance.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder UpdateConfiguration(object configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var currentConfig = GetConfiguredProtocols().FirstOrDefault();
        if (configuration is ITransactorConfig typedConfiguration)
        {
            return Configure(
                currentConfig == null
                    ? typedConfiguration
                    : ConfigurationUpdateExtensions.UpdateConfiguration<ITransactorConfig>(
                        currentConfig,
                        typedConfiguration
                    )
            );
        }

        if (currentConfig == null)
            throw new InvalidOperationException(
                "Transaction configuration is not set and cannot be inferred from an object patch. Configure a concrete transaction configuration first."
            );
        return Configure(currentConfig.UpdateConfiguration(configuration));
    }

    /// <summary>Returns the configured protocols in transaction selection order.</summary>
    private ITransactorConfig[] GetConfiguredProtocols()
    {
        ITransactorConfig?[] protocols = [Http, Grpc, Temporal];
        return protocols.OfType<ITransactorConfig>().ToArray();
    }

    private TransactionBuilder Reset()
    {
        Http = null;
        Grpc = null;
        Temporal = null;
        return this;
    }

    /// <summary>
    /// Selects the transaction protocol and replaces any previous protocol configuration.
    /// </summary>
    /// <remarks>
    /// Stores settings on this builder for validation and action construction.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Transactions" />
    public TransactionBuilder Configure(ITransactorConfig config)
    {
        Reset();
        switch (config)
        {
            case HttpTransactorConfig httpTransactorConfig:
                Http = httpTransactorConfig;
                break;
            case GrpcTransactorConfig grpcTransactorConfig:
                Grpc = grpcTransactorConfig;
                break;
            case TemporalTransactorConfig temporal:
                Temporal = temporal;
                break;
        }

        return this;
    }

    /// <summary>
    /// Builds a runtime transaction action with validated transactor configuration and policy pipeline.
    /// Failures are collected in <paramref name="actionFailures"/> and return null.
    /// </summary>
    internal Transaction? Build(
        InternalContext context,
        IList<ActionFailure> actionFailures,
        string sessionName
    )
    {
        ITransactorConfig? type = null;
        IDisposable? ownedResource = null;
        try
        {
            var protocols = GetConfiguredProtocols();
            type =
                protocols.FirstOrDefault()
                ?? throw new InvalidOperationException(
                    $"Missing supported type in transaction {Name}"
                );
            if (protocols.Length > 1)
            {
                var conflictingConfigs = protocols.Select(config => config.GetType().Name);
                throw new InvalidOperationException(
                    $"Multiple configurations provided for Transaction '{Name}': {string.Join(", ", conflictingConfigs)}. "
                        + "Only one type is allowed at a time."
                );
            }

            if (type is TemporalTransactorConfig)
            {
                var errors = Validate(new ValidationContext(this)).ToArray();
                if (errors.Length > 0)
                    throw new ValidationException(
                        string.Join(" ", errors.Select(error => error.ErrorMessage))
                    );
            }

            var timeout = TimeSpan.FromMilliseconds(TimeoutMs!.Value);
            var deserializerSpecificType = OutputDeserialize?.SpecificType?.GetConfiguredType();

            var overrideRequest = new TransactionOverrideRequest(
                Name!,
                type,
                context.Logger,
                timeout
            );
            var policies = PolicyBuilder.BuildPolicies(Policies);
            var suppliedTransactor = context
                .GetSessionActionOverrides()
                ?.Transaction?.Invoke(overrideRequest);
            var transactor =
                suppliedTransactor
                ?? TransactorFactory.CreateTransactor(type, context.Logger, timeout);

            if (suppliedTransactor == null)
                ownedResource = transactor as IDisposable;

            return new Transaction(
                Name!,
                transactor,
                Stage,
                InputDataFilter,
                OutputDataFilter,
                policies,
                Loop,
                Parallel?.Parallelism,
                Iterations,
                SleepTimeMs,
                InputSerialize?.Serializer,
                OutputDeserialize?.Deserializer,
                deserializerSpecificType,
                DataSourcePatterns,
                DataSourceNames,
                context.Logger,
                SendEmptyRequest,
                ownedResource,
                Temporal?.ConfigurationDataSource
            )
            {
                CaptureLimit = CaptureLimit,
                StreamInputs = StreamInputs,
                AsyncRequests = AsyncRequests,
            };
        }
        catch (Exception e)
        {
            ownedResource?.Dispose();
            actionFailures.AppendActionFailure(
                e,
                sessionName,
                context.Logger,
                nameof(Transaction),
                Name!,
                type?.GetType().Name
            );
        }

        return null;
    }
}
