using System.Collections.Concurrent;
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
using QaaS.Framework.SDK.Session.MetaDataObjects;
using QaaS.Framework.Serialization;
using QaaS.Framework.Serialization.Deserializers;
using QaaS.Framework.Serialization.Serializers;
using QaaS.Runner.Sessions.Extensions;

namespace QaaS.Runner.Sessions.Actions.Transactions;

public class Transaction : StagedAction
{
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
    private readonly ITransactor? _transactor;
    private readonly IAsyncTransactor? _asyncTransactor;
    private readonly IAsyncConnectable? _asyncConnectable;
    private ConcurrentBag<ActionFailure>? _actionFailures;
    private string? _sessionName;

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
        )
    { }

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
        bool sendEmptyRequest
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
            sendEmptyRequest
        )
    { }

    internal Transaction(
        string name,
        IAsyncTransactor asyncTransactor,
        int stage,
        DataFilter inputDataFilter,
        DataFilter outputDataFilter,
        Policy? policies,
        bool loop,
        int? parallelism,
        int iterations,
        ulong sleepTimeMs,
        Type? deserializerSpecificType,
        string[]? dataSourcePatterns,
        string[]? dataSourceNames,
        ILogger logger
    )
        : this(
            name,
            null,
            asyncTransactor,
            stage,
            inputDataFilter,
            outputDataFilter,
            policies,
            loop,
            parallelism,
            iterations,
            sleepTimeMs,
            null,
            null,
            deserializerSpecificType,
            dataSourcePatterns,
            dataSourceNames,
            logger,
            false
        )
    { }

    private Transaction(
        string name,
        ITransactor? transactor,
        IAsyncTransactor? asyncTransactor,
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
        bool sendEmptyRequest
    )
        : base(name, stage, policies, logger)
    {
        if (transactor is null && asyncTransactor is null)
            throw new ArgumentException("A synchronous or asynchronous transactor is required.");

        if (transactor is not null && asyncTransactor is not null)
            throw new ArgumentException("Only one transactor execution mode may be configured.");

        _transactor = transactor;
        _asyncTransactor = asyncTransactor;
        _asyncConnectable = asyncTransactor as IAsyncConnectable;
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
            transactor?.GetType() ?? asyncTransactor!.GetType(),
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
            _generatedData = EnumerableExtensions
                .GetFilteredConfigurationObjectList(
                    dataSources.ToImmutableList(),
                    _dataSourcePatterns,
                    RegexFilters.DataSource,
                    "DataSource List"
                )
                .Union(
                    EnumerableExtensions.GetFilteredConfigurationObjectList(
                        dataSources.ToImmutableList(),
                        _dataSourceNames,
                        NameFilters.DataSource,
                        "DataSource List"
                    )
                )
                .SelectMany(ds =>
                    ds.Retrieve(
                        ranSessions.Where(sessionData => sessionData != null).ToImmutableList()!
                    )
                );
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
        if (_transactor is null)
            throw new InvalidOperationException("This transaction is configured for asynchronous execution.");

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

    internal override async Task<InternalCommunicationData<object>> ActAsync(
        CancellationToken cancellationToken = default
    )
    {
        if (_asyncTransactor is null)
            return Act();

        if (_asyncConnectable is null)
        {
            throw new InvalidOperationException(
                $"Asynchronous transactor {_asyncTransactor.GetType().Name} must implement {nameof(IAsyncConnectable)}."
            );
        }

        var data = new InternalCommunicationData<object>
        {
            Input = new List<DetailedData<object>>(),
            InputSerializationType = GetInputCommunicationSerializationType(),
            Output = new List<DetailedData<object>?>(),
            OutputSerializationType = GetOutputCommunicationSerializationType(),
        };

        Policies?.SetupChain();
        await _asyncConnectable.ConnectAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var shouldAct = true;
            var iteration = 0;
            while (shouldAct)
            {
                Logger.LogDebug(
                    "Starting async transaction {ActionName} iteration {Iteration}. Mode={Mode}",
                    Name,
                    iteration + 1,
                    _loop ? "Loop" : "FixedIterations"
                );
                shouldAct = await TransactAsync(data, cancellationToken).ConfigureAwait(false)
                    && (_loop || _iterations > ++iteration);
                Logger.LogDebug(
                    "Finished async transaction {ActionName} iteration {Iteration}. Sleeping {SleepTimeMs} ms",
                    Name,
                    iteration,
                    _sleepTimeMs
                );
                if (shouldAct && _sleepTimeMs > 0)
                    await Task.Delay((int)_sleepTimeMs, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _receivedRunningCommunicationData.Data.CompleteAdding();
            _sentRunningCommunicationData.Data.CompleteAdding();
            await _asyncConnectable.DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
            Logger.LogDebug(
                "Finished async transaction {ActionName}. Inputs={InputCount}, Outputs={OutputCount}",
                Name,
                data.Input?.Count ?? 0,
                data.Output?.Count ?? 0
            );
        }

        return data;
    }

    internal override void SetFailureSink(
        ConcurrentBag<ActionFailure> actionFailures,
        string sessionName
    )
    {
        _actionFailures = actionFailures;
        _sessionName = sessionName;
    }

    private SerializationType? GetInputCommunicationSerializationType()
    {
        return (_transactor?.GetInputCommunicationSerializationType()
                ?? _asyncTransactor?.GetInputCommunicationSerializationType())
            ?? _serializationType;
    }

    private SerializationType? GetOutputCommunicationSerializationType()
    {
        return (_transactor?.GetOutputCommunicationSerializationType()
                ?? _asyncTransactor?.GetOutputCommunicationSerializationType())
            ?? _deserializationType;
    }

    /// <summary>
    /// Activate transact mechanism single time on generated data.
    /// </summary>
    /// <returns>True if should continue and false if not.</returns>
    private bool Transact(InternalCommunicationData<object> actData)
    {
        var transactor = _transactor
            ?? throw new InvalidOperationException("This transaction is configured for asynchronous execution.");
        var indexedDataToTransact = _iterableSerializableSaveIterator
            .IterateEnumerable()
            .Select((data, pairIndex) => (data, pairIndex));
        // Parallel execution materializes input before workers index into IteratedData.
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
                        transactionData = transactor.Transact(item.data);
                    }
                    finally
                    {
                        _parallelismSemaphore?.Release();
                    }

                    var iteratedDataItem =
                        _iterableSerializableSaveIterator.GetDataBeforeSerialization(
                            item.pairIndex
                        );

                    LogData(
                        actData,
                        iteratedDataItem
                            .CloneDetailed(transactionData.Item1.Timestamp)
                            .AddIoMatchIndexToDetailedData(item.pairIndex),
                        InputOutputState.OnlyInput
                    );
                    var response = transactionData.Item2?.AddIoMatchIndexToDetailedData(
                        item.pairIndex
                    );
                    if (response != null)
                    {
                        LogData(
                            actData,
                            response
                                .CloneDetailed(transactionData.Item2?.Timestamp)
                                .AddIoMatchIndexToDetailedData(item.pairIndex),
                            InputOutputState.OnlyOutput
                        );
                    }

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

    private async Task<bool> TransactAsync(
        InternalCommunicationData<object> actData,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var indexedDataToTransact = _iterableSerializableSaveIterator
                .IterateWithOriginal()
                .Select((data, pairIndex) => (data, pairIndex));

            if (_parallelism is null)
            {
                foreach (var item in indexedDataToTransact)
                {
                    if (
                        !await TransactAsyncItem(
                                actData,
                                item.data,
                                item.pairIndex,
                                cancellationToken
                            )
                            .ConfigureAwait(false)
                    )
                        return false;
                }

                return true;
            }

            var results = await Task.WhenAll(
                    indexedDataToTransact
                        .ToList()
                        .Select(item =>
                            TransactAsyncItem(actData, item.data, item.pairIndex, cancellationToken)
                        )
                )
                .ConfigureAwait(false);
            return results.All(result => result);
        }
        catch (StopActionException)
        {
            Logger.LogDebug("Policy ruled async Transaction action {ActionName} to be stopped", Name);
            return false;
        }
    }

    private async Task<bool> TransactAsyncItem(
        InternalCommunicationData<object> actData,
        (Data<object> Original, Data<object> Serialized) item,
        int pairIndex,
        CancellationToken cancellationToken
    )
    {
        var semaphore = _parallelismSemaphore;
        if (semaphore is not null)
            await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            Tuple<DetailedData<object>, DetailedData<object>?> transactionData;
            try
            {
                transactionData = await _asyncTransactor!
                    .TransactAsync(item.Serialized, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (StopActionException)
            {
                Logger.LogDebug("Policy ruled async Transaction action {ActionName} to be stopped", Name);
                return false;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                LogAsyncTransactionFailure(actData, item.Original, pairIndex, exception);
                return true;
            }

            LogData(
                actData,
                transactionData.Item1
                    .CloneDetailed(transactionData.Item1.Timestamp)
                    .AddIoMatchIndexToDetailedData(pairIndex),
                InputOutputState.OnlyInput
            );

            if (transactionData.Item2 is not null)
            {
                LogData(
                    actData,
                    transactionData.Item2
                        .CloneDetailed(transactionData.Item2.Timestamp)
                        .AddIoMatchIndexToDetailedData(pairIndex),
                    InputOutputState.OnlyOutput
                );
            }

            if (Policies is not null)
            {
                lock (Policies)
                {
                    if (!Policies.RunChain())
                        throw new StopActionException("Policy ruled to be stopped");
                }
            }

            return true;
        }
        finally
        {
            semaphore?.Release();
        }
    }

    private void LogAsyncTransactionFailure(
        InternalCommunicationData<object> actData,
        Data<object> originalInput,
        int pairIndex,
        Exception exception
    )
    {
        var metadata = originalInput.MetaData;
        if (exception is TemporalActivityFailedException failed)
        {
            metadata = (metadata ?? new MetaData()) with
            {
                Temporal = new Temporal
                {
                    ActivityId = failed.ActivityId,
                    RunId = failed.RunId,
                },
            };
        }
        else if (exception is TemporalActivityWaitTimeoutException timedOut)
        {
            metadata = (metadata ?? new MetaData()) with
            {
                Temporal = new Temporal
                {
                    ActivityId = timedOut.ActivityId,
                    RunId = timedOut.RunId,
                },
            };
        }

        LogData(
            actData,
            new DetailedData<object>
            {
                Body = originalInput.Body,
                MetaData = metadata,
                Timestamp = DateTime.UtcNow,
            }.AddIoMatchIndexToDetailedData(pairIndex),
            InputOutputState.OnlyInput
        );

        _actionFailures?.AppendActionFailure(
            exception,
            _sessionName ?? string.Empty,
            Logger,
            nameof(Transaction),
            Name,
            _asyncTransactor?.GetType().Name
        );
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
