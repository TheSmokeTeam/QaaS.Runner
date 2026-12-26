using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using QaaS.Framework.Policies;
using QaaS.Framework.Policies.Exceptions;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.ConfigurationObjectFilters;
using QaaS.Framework.SDK.ConfigurationObjects;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Extensions;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.CommunicationDataObjects;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Framework.Serialization;
using QaaS.Framework.Serialization.Deserializers;
using QaaS.Framework.Serialization.Serializers;
using QaaS.Runner.Sessions.Extensions;

namespace QaaS.Runner.Sessions.Actions.Transactions;

public class Transaction : StagedAction
{
    private readonly string? _configurationDataSource;
    private object? _configurationBody;
    private readonly string[]? _dataSourceNames;
    private readonly string[]? _dataSourcePatterns;
    private readonly SerializationType? _deserializationType;

    private readonly IDeserializer? _deserializer;
    private readonly Type? _deserializerSpecificType;
    private readonly DataFilter _inputDataFilter;
    private readonly int _iterations;
    private readonly bool _loop;
    private readonly int? _parallelism;
    private readonly SemaphoreSlim? _parallelismSemaphore;
    private ulong _sleepTimeMs;
    private readonly DataFilter _outputDataFilter;

    private readonly SerializationType? _serializationType;
    private readonly ISerializer? _serializer;
    private readonly bool _sendEmptyRequest;
    private readonly ITransactor _transactor;
    private readonly IDisposable? _ownedResource;

    private IEnumerable<Data<object>>? _generatedData;
    private IterableSerializableDataIterator _iterableSerializableSaveIterator = default!;
    private RunningCommunicationData<object> _receivedRunningCommunicationData;
    private RunningCommunicationData<object> _sentRunningCommunicationData;

    public Transaction(
        string name,
        ITransactor transactor,
        int stage,
        DataFilter inputDataFilter,
        DataFilter outputDataFilter,
        Policy? policies,
        bool loop,
        int? parallelism,
        int iterations,
        ulong sleepTimeMs,
        SerializationType? serializationType,
        SerializationType? deserializationType,
        Type? deserializerSpecificType,
        string[]? dataSourcePatterns,
        string[]? dataSourceNames,
        ILogger logger
    )
        : this(
            name,
            transactor,
            stage,
            inputDataFilter,
            outputDataFilter,
            policies,
            loop,
            parallelism,
            iterations,
            sleepTimeMs,
            serializationType,
            deserializationType,
            deserializerSpecificType,
            dataSourcePatterns,
            dataSourceNames,
            logger,
            false
        ) { }

    internal Transaction(
        string name,
        ITransactor transactor,
        int stage,
        DataFilter inputDataFilter,
        DataFilter outputDataFilter,
        Policy? policies,
        bool loop,
        int? parallelism,
        int iterations,
        ulong sleepTimeMs,
        SerializationType? serializationType,
        SerializationType? deserializationType,
        Type? deserializerSpecificType,
        string[]? dataSourcePatterns,
        string[]? dataSourceNames,
        ILogger logger,
        bool sendEmptyRequest,
        IDisposable? ownedResource = null,
        string? configurationDataSource = null
    )
        : base(name, stage, policies, logger)
    {
        _transactor = transactor;
        _ownedResource = ownedResource;
        _configurationDataSource = configurationDataSource;
        _inputDataFilter = inputDataFilter;
        _outputDataFilter = outputDataFilter;
        _dataSourceNames = dataSourceNames;
        _sleepTimeMs = sleepTimeMs;
        _dataSourcePatterns = dataSourcePatterns;
        _loop = loop;
        _parallelism = parallelism;
        _parallelismSemaphore = parallelism is { } p ? new SemaphoreSlim(p, p) : null;
        _iterations = iterations;
        _serializationType = sendEmptyRequest ? null : serializationType;
        _deserializationType = deserializationType;
        _deserializer = DeserializerFactory.BuildDeserializer(deserializationType);
        _deserializerSpecificType = deserializerSpecificType;
        _serializer = SerializerFactory.BuildSerializer(_serializationType);
        _sendEmptyRequest = sendEmptyRequest;
        Logger.LogInformation(
            "Initializing Transaction {Name} with transactor of type {TransactorType} with Input Serializer {Serializer} and Output Deserializer {Deserializer}",
            Name,
            transactor.GetType(),
            _serializer,
            _deserializer
        );
        _sentRunningCommunicationData = new RunningCommunicationData<object>
        {
            Name = Name,
            SerializationType = GetInputCommunicationSerializationType(),
        };
        _receivedRunningCommunicationData = new RunningCommunicationData<object>
        {
            Name = Name,
            SerializationType = GetOutputCommunicationSerializationType(),
        };
    }

    /// <summary>Releases the transaction's worker limit and factory-owned protocol resources.</summary>
    public override void Dispose()
    {
        _ownedResource?.Dispose();
        _parallelismSemaphore?.Dispose();
        base.Dispose();
    }

    public void InitializeIterableSerializableSaveIterator(
        List<SessionData?> ranSessions,
        List<DataSource> dataSources
    )
    {
        if (_sendEmptyRequest)
        {
            _generatedData = [new Data<object> { Body = Array.Empty<byte>() }];
            _iterableSerializableSaveIterator = new IterableSerializableDataIterator(
                _generatedData,
                null
            );
        }
        else
        {
            var sessions = ranSessions.OfType<SessionData>().ToImmutableList();
            var sources = dataSources.ToImmutableList();
            var primary = EnumerableExtensions
                .GetFilteredConfigurationObjectList(
                    sources,
                    _dataSourcePatterns,
                    RegexFilters.DataSource,
                    "DataSource List"
                )
                .Union(
                    EnumerableExtensions.GetFilteredConfigurationObjectList(
                        sources,
                        _dataSourceNames,
                        NameFilters.DataSource,
                        "DataSource List"
                    )
                );
            if (_configurationDataSource is { } name)
            {
                var matches = sources
                    .Where(ds => NameFilters.DataSource(ds, name))
                    .Take(2)
                    .ToArray();
                if (matches.Length != 1)
                    throw new InvalidOperationException(
                        $"Temporal.ConfigurationDataSource '{name}' must match exactly one source."
                    );
                primary = primary.Where(ds => !NameFilters.DataSource(ds, name)).ToArray();
                if (!primary.Any())
                    throw new InvalidOperationException(
                        $"Select a primary input source in addition to Temporal.ConfigurationDataSource '{name}'."
                    );
                var settings = matches[0].Retrieve(sessions).Take(2).ToArray();
                if (settings.Length != 1)
                    throw new InvalidOperationException(
                        $"Temporal.ConfigurationDataSource '{name}' must yield exactly one item."
                    );
                _configurationBody = settings[0].Body;
            }
            _generatedData = primary.SelectMany(ds => ds.Retrieve(sessions));
            _iterableSerializableSaveIterator = new IterableSerializableDataIterator(
                _generatedData,
                _serializer
            );
        }
        Logger.LogDebug(
            "Prepared transaction {ActionName}. DataSourceNames={DataSourceNames}, DataSourcePatterns={DataSourcePatterns}, SendEmptyRequest={SendEmptyRequest}, Parallelism={Parallelism}",
            Name,
            _dataSourceNames == null ? "<none>" : string.Join(", ", _dataSourceNames),
            _dataSourcePatterns == null ? "<none>" : string.Join(", ", _dataSourcePatterns),
            _sendEmptyRequest,
            _parallelism
        );
    }

    internal override InternalCommunicationData<object> Act()
    {
        // transaction initializes both input and output
        var data = new InternalCommunicationData<object>
        {
            Input = new List<DetailedData<object>>(),
            InputSerializationType = GetInputCommunicationSerializationType(),
            Output = new List<DetailedData<object>?>(),
            OutputSerializationType = GetOutputCommunicationSerializationType(),
        };

        var shouldAct = true;
        Policies?.SetupChain();
        int iteration = 0;
        while (shouldAct)
        {
            Logger.LogDebug(
                "Starting transaction {ActionName} iteration {Iteration}. Mode={Mode}",
                Name,
                iteration + 1,
                _loop ? "Loop" : "FixedIterations"
            );
            shouldAct = Transact(data) && (_loop || _iterations > ++iteration);
            Logger.LogDebug(
                "Finished transaction {ActionName} iteration {Iteration}. Sleeping {SleepTimeMs} ms",
                Name,
                iteration,
                _sleepTimeMs
            );
            Thread.Sleep((int)_sleepTimeMs);
        }

        _receivedRunningCommunicationData.Data.CompleteAdding();
        _sentRunningCommunicationData.Data.CompleteAdding();
        Logger.LogDebug(
            "Finished transaction {ActionName}. Inputs={InputCount}, Outputs={OutputCount}",
            Name,
            data.Input?.Count ?? 0,
            data.Output?.Count ?? 0
        );
        return data;
    }

    private SerializationType? GetInputCommunicationSerializationType()
    {
        return _transactor.GetInputCommunicationSerializationType() ?? _serializationType;
    }

    private SerializationType? GetOutputCommunicationSerializationType()
    {
        return _transactor.GetOutputCommunicationSerializationType() ?? _deserializationType;
    }

    /// <summary>
    /// Activate transact mechanism single time on generated data.
    /// </summary>
    /// <returns>True if should continue and false if not.</returns>
    private bool Transact(InternalCommunicationData<object> actData)
    {
        var iterationOffset = _iterableSerializableSaveIterator.IteratedData.Count;
        var indexedDataToTransact = _iterableSerializableSaveIterator
            .IterateWithOriginal()
            .Select((data, pairIndex) => (data.Original, data.Serialized, pairIndex));
        // Parallel execution materializes input before starting workers.
        // Sequential execution enumerates the input lazily.
        if (_parallelism != null)
            indexedDataToTransact = indexedDataToTransact.ToList();

        try
        {
            _iterableSerializableSaveIterator.ApplyToAll(
                indexedDataToTransact,
                item =>
                {
                    Tuple<DetailedData<object>, DetailedData<object>?> transactionData;
                    try
                    {
                        _parallelismSemaphore?.Wait();
                        var request = item.Serialized;
                        if (_configurationDataSource != null)
                            request = request with
                            {
                                Body = new TemporalActivityArguments(
                                    request.Body,
                                    _configurationBody
                                ),
                            };
                        transactionData = _transactor.Transact(request);
                    }
                    finally
                    {
                        _parallelismSemaphore?.Release();
                    }

                    var sent = transactionData.Item1;
                    var input = item.Original.CloneDetailed(sent.Timestamp);
                    var matchIndex = item.pairIndex;
                    if (_transactor is TemporalProtocol)
                    {
                        // Temporal repeats carry distinct execution references across source passes.
                        input = input with
                        {
                            MetaData = sent.MetaData,
                        };
                        matchIndex = checked(iterationOffset + item.pairIndex);
                    }

                    LogData(
                        actData,
                        input.AddIoMatchIndexToDetailedData(matchIndex),
                        InputOutputState.OnlyInput
                    );
                    if (transactionData.Item2 is { } response)
                        LogData(
                            actData,
                            response
                                .CloneDetailed(response.Timestamp)
                                .AddIoMatchIndexToDetailedData(matchIndex),
                            InputOutputState.OnlyOutput
                        );

                    if (Policies != null)
                    {
                        lock (Policies)
                        {
                            if (!Policies.RunChain())
                                throw new StopActionException("Policy ruled to be stopped");
                        }
                    }
                },
                _parallelism != null,
                _parallelism ?? 1
            );
        }
        catch (StopActionException)
        {
            Logger.LogDebug("Policy ruled Transaction action to be stopped");
            return false;
        }

        return true;
    }

    private DetailedData<object> GetDeserializedData(DetailedData<object> readData)
    {
        return new DetailedData<object>
        {
            Body = _deserializer!.Deserialize(
                readData.CastObjectData<byte[]>().Body,
                _deserializerSpecificType
            ),
            MetaData = readData.MetaData,
            Timestamp = readData.Timestamp,
        };
    }

    internal override void ExportRunningCommunicationData(
        InternalContext context,
        string sessionName
    )
    {
        _receivedRunningCommunicationData = new RunningCommunicationData<object>
        {
            Name = Name,
            SerializationType = GetOutputCommunicationSerializationType(),
        };
        var runningSession = context.GetRunningSession(sessionName);
        runningSession.Inputs!.Add(_sentRunningCommunicationData);
        runningSession.Outputs!.Add(_receivedRunningCommunicationData);
    }

    protected internal override void LogData(
        InternalCommunicationData<object> actData,
        DetailedData<object> itemBeforeSerialization,
        InputOutputState? saveData = null
    )
    {
        switch (saveData)
        {
            case InputOutputState.OnlyInput:
                LogInputData(actData, itemBeforeSerialization);
                break;
            case InputOutputState.OnlyOutput:
                LogOutputData(actData, itemBeforeSerialization);
                break;
        }
    }

    private void LogInputData(
        InternalCommunicationData<object> actData,
        DetailedData<object> itemBeforeSerialization
    )
    {
        itemBeforeSerialization = itemBeforeSerialization.FilterData(_inputDataFilter);
        lock (actData.Input!)
        {
            actData.Input!.Add(itemBeforeSerialization);
        }

        _sentRunningCommunicationData.Data.Add(itemBeforeSerialization);
        _sentRunningCommunicationData.Queue.Enqueue(itemBeforeSerialization);
    }

    private void LogOutputData(
        InternalCommunicationData<object> actData,
        DetailedData<object> itemBeforeSerialization
    )
    {
        itemBeforeSerialization = (
            _deserializer != null
                ? GetDeserializedData(itemBeforeSerialization)
                : itemBeforeSerialization
        ).FilterData(_outputDataFilter);
        lock (actData.Output!)
        {
            actData.Output!.Add(itemBeforeSerialization);
        }
        _receivedRunningCommunicationData.Data.Add(itemBeforeSerialization);
        _receivedRunningCommunicationData.Queue.Enqueue(itemBeforeSerialization);
    }
}
