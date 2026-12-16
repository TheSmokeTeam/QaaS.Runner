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
using QaaS.Runner.Infrastructure;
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
    private int _temporalIndex;
    internal bool StreamInputs { get; init; }
    internal bool AsyncRequests { get; init; }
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
        if (parallelism is { } degree)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(degree, "initialCount");
            ArgumentOutOfRangeException.ThrowIfZero(degree, "maxCount");
        }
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

    /// <summary>Releases the factory-owned protocol resources.</summary>
    public override void Dispose()
    {
        _ownedResource?.Dispose();
        base.Dispose();
    }

    public void InitializeIterableSerializableSaveIterator(
        List<SessionData?> ranSessions,
        List<DataSource> dataSources
    )
    {
        _temporalIndex = 0;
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
            var primary = Selection.Sources(dataSources, _dataSourcePatterns, _dataSourceNames);
            if (_configurationDataSource is { } name)
            {
                var matches = dataSources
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
        if (Logger.IsEnabled(LogLevel.Debug))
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
        var data = Begin();
        var iteration = 0;
        bool repeat;
        do
        {
            StartIteration(iteration);
            repeat = EndIteration(Transact(data), ref iteration);
            Thread.Sleep((int)_sleepTimeMs);
        } while (repeat);
        return Complete(data);
    }

    internal async Task<InternalCommunicationData<object>> ActAsync()
    {
        try
        {
            var send = BindAsyncRequest();
            var data = Begin();
            var iteration = 0;
            bool repeat;
            do
            {
                StartIteration(iteration);
                var completed = await TransactAsync(data, send).ConfigureAwait(false);
                repeat = EndIteration(completed, ref iteration);
                if (_sleepTimeMs != 0)
                    await Task.Delay((int)_sleepTimeMs).ConfigureAwait(false);
            } while (repeat);
            return Complete(data);
        }
        finally
        {
            // A native transport can complete its last request inline on the callback
            // that shutdown waits for. Leave that callback before synchronous session
            // cleanup, once per action (including failures), never once per request.
            if (_ownedResource is IAsyncDisposable)
                await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        }
    }

    private InternalCommunicationData<object> Begin()
    {
        var data = new InternalCommunicationData<object>
        {
            Input = new List<DetailedData<object>>(),
            InputSerializationType = GetInputCommunicationSerializationType(),
            Output = new List<DetailedData<object>?>(),
            OutputSerializationType = GetOutputCommunicationSerializationType(),
        };

        Policies?.SetupChain();
        return data;
    }

    private void StartIteration(int iteration) =>
        Logger.LogDebug(
            "Starting transaction {ActionName} iteration {Iteration}. Mode={Mode}",
            Name,
            iteration + 1,
            _loop ? "Loop" : "FixedIterations"
        );

    private bool EndIteration(bool completed, ref int iteration)
    {
        var repeat = completed && (_loop || _iterations > ++iteration);
        Logger.LogDebug(
            "Finished transaction {ActionName} iteration {Iteration}. Sleeping {SleepTimeMs} ms",
            Name,
            iteration,
            _sleepTimeMs
        );
        return repeat;
    }

    private InternalCommunicationData<object> Complete(InternalCommunicationData<object> data)
    {
        RunningHistory.Complete(_receivedRunningCommunicationData);
        RunningHistory.Complete(_sentRunningCommunicationData);
        ReportCapture();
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

    private IEnumerable<(Data<object> Original, Data<object> Serialized, int Index)> Requests()
    {
        // Temporal returns a separate execution reference per start, across all iterations.
        // Other protocols retain their existing index relative to each input enumeration.
        var index = 0;
        foreach (
            var pair in _iterableSerializableSaveIterator.IterateWithOriginal(saveHistory: false)
        )
        {
            var request = pair.Serialized;
            if (_configurationDataSource != null)
                request = new Data<object>
                {
                    Body = new TemporalActivityArguments(request.Body, _configurationBody),
                    MetaData = request.MetaData,
                };
            yield return (
                pair.Original,
                request,
                _transactor is TemporalProtocol ? checked(_temporalIndex++) : checked(index++)
            );
        }
    }

    private IEnumerable<(
        Data<object> Original,
        Data<object> Serialized,
        int Index
    )> PrepareRequests()
    {
        // Preserve the existing all-input preparation and its failure timing by default.
        var requests = Requests();
        return _parallelism != null && !StreamInputs ? requests.ToList() : requests;
    }

    private bool Transact(InternalCommunicationData<object> data)
    {
        var requests = PrepareRequests();
        try
        {
            _iterableSerializableSaveIterator.ApplyToAll(
                requests,
                item =>
                    RecordResponse(
                        data,
                        item.Original,
                        item.Index,
                        _transactor.Transact(item.Serialized)
                    ),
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

    private delegate Task<Tuple<DetailedData<object>, DetailedData<object>?>> AsyncRequest(
        Data<object> input
    );

    // Keep ITransactor and the synchronous package contract compatible. Resolve a
    // public async overload only when requested, once per action and before enumeration.
    private AsyncRequest BindAsyncRequest()
    {
        var type = _transactor.GetType();
        var method = type.GetMethod("TransactAsync", [typeof(Data<object>)]);
        if (
            method == null
            || method.IsStatic
            || method.ContainsGenericParameters
            || method.ReturnType != typeof(Task<Tuple<DetailedData<object>, DetailedData<object>>>)
        )
            throw new NotSupportedException(
                $"AsyncRequests requires {type.Name} to expose TransactAsync(Data<object>). "
                    + "Use a compatible QaaS.Framework.Protocols package or disable AsyncRequests."
            );
        return method.CreateDelegate<AsyncRequest>(_transactor);
    }

    private async Task<bool> TransactAsync(
        InternalCommunicationData<object> data,
        AsyncRequest send
    )
    {
        var requests = PrepareRequests();
        async ValueTask Execute(
            (Data<object> Original, Data<object> Serialized, int Index) item,
            CancellationToken _
        )
        {
            // Policy stops prevent new work. Requests already on the wire must finish and be recorded.
            var result = await send(item.Serialized).ConfigureAwait(false);
            RecordResponse(data, item.Original, item.Index, result);
        }

        Task? workers = null;
        try
        {
            if (_parallelism is { } degree)
            {
                workers = Parallel.ForEachAsync(
                    requests,
                    new ParallelOptions { MaxDegreeOfParallelism = degree },
                    Execute
                );
                await workers.ConfigureAwait(false);
            }
            else
                foreach (var item in requests)
                    await Execute(item, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception) when (workers?.Exception != null)
        {
            // Await rethrows one error. A policy stop must never hide a transport
            // or generator failure reported by another worker.
            var failures = workers.Exception;
            if (!failures.Flatten().InnerExceptions.All(error => error is StopActionException))
                throw failures;
        }
        catch (StopActionException)
        {
            // The sequential path reports a single policy stop.
        }

        Logger.LogDebug("Policy ruled Transaction action to be stopped");
        return false;
    }

    private void RecordResponse(
        InternalCommunicationData<object> data,
        Data<object> original,
        int index,
        Tuple<DetailedData<object>, DetailedData<object>?> result
    )
    {
        var (sent, response) = result;
        if (CaptureNext())
        {
            // The original may be a derived generator record with its own copy
            // constructor. Copy its body directly and use the Temporal execution
            // reference from the sent message when present.
            var input = original.IndexedSnapshot(
                sent.Timestamp,
                index,
                _transactor is TemporalProtocol ? sent : null
            );
            LogSnapshot(data, input, InputOutputState.OnlyInput);
            if (response != null)
                LogSnapshot(
                    data,
                    response.IndexedSnapshot(response.Timestamp, index),
                    InputOutputState.OnlyOutput
                );
        }
        else
            response?.DeserializeBody(_deserializer, _deserializerSpecificType);

        ApplyPolicies();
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

    // IndexedSnapshot already owns a fresh record. Only the built-in transaction
    // can reuse it. An override must still receive the unfiltered wire data.
    private void LogSnapshot(
        InternalCommunicationData<object> actData,
        DetailedData<object> snapshot,
        InputOutputState direction
    )
    {
        if (GetType() != typeof(Transaction))
        {
            LogData(actData, snapshot, direction);
            return;
        }

        LogMessage(actData, snapshot, direction, ownsSnapshot: true);
    }

    protected internal override void LogData(
        InternalCommunicationData<object> actData,
        DetailedData<object> itemBeforeSerialization,
        InputOutputState? saveData = null
    ) => LogMessage(actData, itemBeforeSerialization, saveData, ownsSnapshot: false);

    private void LogMessage(
        InternalCommunicationData<object> actData,
        DetailedData<object> message,
        InputOutputState? direction,
        bool ownsSnapshot
    )
    {
        var synchronize = !ownsSnapshot || _parallelism > 1;
        RunningCommunicationData<object> running;
        switch (direction)
        {
            case InputOutputState.OnlyInput:
                if (!ownsSnapshot || !KeepAll(_inputDataFilter))
                    message = message.FilterData(_inputDataFilter);

                Append(actData.Input!, message, synchronize);
                running = _sentRunningCommunicationData;
                break;
            case InputOutputState.OnlyOutput:
                if (!ownsSnapshot || _deserializer != null || !KeepAll(_outputDataFilter))
                    message = message.DeserializeAndFilter(
                        _outputDataFilter,
                        _deserializer,
                        _deserializerSpecificType
                    );

                Append(actData.Output!, message, synchronize);
                running = _receivedRunningCommunicationData;
                break;
            default:
                return;
        }

        RunningHistory.Record(running, message);
    }

    private static bool KeepAll(DataFilter filter) =>
        filter.Body && filter.MetaData && filter.Timestamp;
}
