using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using QaaS.Framework.SDK.ConfigurationObjects;
using QaaS.Framework.SDK.Extensions;
using QaaS.Framework.SDK.Session;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.Serialization;
using QaaS.Framework.Serialization.Deserializers;
using Qaas.Mocker.CommunicationObjects;
using Qaas.Mocker.CommunicationObjects.ConfigurationObjects.Command;
using QaaS.Runner.Sessions.ConfigurationObjects;
using StackExchange.Redis;
using CommunicationInputOutputState = QaaS.Framework.SDK.ConfigurationObjects.InputOutputState;

namespace QaaS.Runner.Sessions.Actions.MockerCommands;

/// <summary>
/// Mocker command that pulls captured input/output payloads from mocker redis queues.
/// </summary>
public class ConsumeMockerCommand : MockerCommand
{
    private readonly ConsumeCommandConfig _consumeConfig;

    private readonly DataFilter _inputDataFilter;

    private readonly IDeserializer? _inputDeserializer;

    private readonly DataFilter _outputDataFilter;

    private readonly IDeserializer? _outputDeserializer;

    public ConsumeMockerCommand(string name, int stage, ConsumeCommandConfig commandConfig, RedisConfig redisConfig,
        string serverName,
        int requestDurationMs, int requestRetries, ILogger logger) : base(
        name, stage, commandConfig, redisConfig, serverName,
        requestDurationMs, requestRetries, logger)
    {
        _inputDeserializer = DeserializerFactory.BuildDeserializer(commandConfig.InputDeserialize?.Deserializer);
        _outputDeserializer = DeserializerFactory.BuildDeserializer(commandConfig.OutputDeserialize?.Deserializer);

        _inputDataFilter = commandConfig.InputDataFilter;
        _outputDataFilter = commandConfig.OutputDataFilter;
        _consumeConfig = (ConsumeCommandConfig)SupportedCommandConfiguration;
    }

    /// <inheritdoc />
    protected override bool HandlesData => true;

    /// <inheritdoc />
    protected override CommandType CommandType => CommandType.Consume;

    /// <summary>
    /// Consumes mocker-captured inputs/outputs, filters them and applies optional deserialization.
    /// </summary>
    protected override (IEnumerable<DetailedData<object>>?, IEnumerable<DetailedData<object>>?)
        AdditionalDataExchangeWithTheMocker()
    {
        if (ServerInputOutputState == InputOutputState.NoInputOutput)
        {
            Logger.LogWarning("Server {ServerName} exposes no input or output queues. Skipping consume step.",
                ServerName);
            return (null, null);
        }

        var inputTypeToDeserializeTo = _consumeConfig.InputDeserialize?.SpecificType?.GetConfiguredType();
        var outputTypeToDeserializeTo = _consumeConfig.OutputDeserialize?.SpecificType?.GetConfiguredType();

        var consumedInputData = ServerInputOutputState is InputOutputState.OnlyInput or InputOutputState.BothInputOutput
            ? Consume(CommunicationMethods.CreateConsumerEndpointInput(ServerName),
                _consumeConfig.TimeoutMs).Select(d => d.FilterData(_inputDataFilter))
            : null;

        var consumedOutputData =
            ServerInputOutputState is InputOutputState.OnlyOutput or InputOutputState.BothInputOutput
                ? Consume(CommunicationMethods.CreateConsumerEndpointOutput(ServerName),
                    _consumeConfig.TimeoutMs).Select(d => d.FilterData(_outputDataFilter))
                : null;

        return (
            _inputDeserializer == null
                ? consumedInputData?.Select(d => d.CastToObjectDetailedData())
                : consumedInputData?.Select(d => d.CastToObjectDetailedData() with
                {
                    Body = _inputDeserializer!.Deserialize(d.Body, inputTypeToDeserializeTo)
                }),
            _outputDeserializer == null
                ? consumedOutputData?.Select(d => d.CastToObjectDetailedData())
                : consumedOutputData?.Select(d => d.CastToObjectDetailedData() with
                {
                    Body = _outputDeserializer!.Deserialize(d.Body, outputTypeToDeserializeTo)
                }));
    }

    /// <inheritdoc />
    protected override SerializationType? GetInputCommunicationSerializationType()
    {
        return _consumeConfig.InputDeserialize?.Deserializer;
    }

    /// <inheritdoc />
    protected override SerializationType? GetOutputCommunicationSerializationType()
    {
        return _consumeConfig.OutputDeserialize?.Deserializer;
    }

    /// <summary>
    /// Reads queue items until timeout; timeout is reset after each successful pop.
    /// </summary>
    private IEnumerable<DetailedData<byte[]>> Consume(string queueName, int timeoutMs)
    {
        Logger.LogDebug("Starting Redis queue consume from {QueueName} with idle timeout {TimeoutMs} ms",
            queueName, timeoutMs);
        var batchSize = _consumeConfig.PopBatchSize;
        ArgumentOutOfRangeException.ThrowIfLessThan(
            batchSize,
            1,
            nameof(_consumeConfig.PopBatchSize)
        );
        var interval = _consumeConfig.PollIntervalMs;
        ArgumentOutOfRangeException.ThrowIfNegative(
            interval,
            nameof(_consumeConfig.PollIntervalMs)
        );
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            // Keep the original single-pop semantics, including on malformed input.
            if (batchSize == 1)
            {
                var value = RedisDatabase.ListLeftPop(queueName);
                if (value.IsNullOrEmpty)
                {
                    if (value.IsNull)
                        PauseAfterEmptyRead(stopwatch, timeoutMs, interval);
                    continue;
                }

                yield return Deserialize(value);
                stopwatch.Restart();
                continue;
            }

            // Redis 6.2+ removes a complete batch atomically and returns it in list order.
            var batch = RedisDatabase.ListLeftPop(queueName, batchSize, CommandFlags.None);
            if (batch is not { Length: > 0 })
            {
                PauseAfterEmptyRead(stopwatch, timeoutMs, interval);
                continue;
            }

            foreach (var value in batch)
            {
                if (value.IsNullOrEmpty)
                    continue;

                yield return Deserialize(value);
                stopwatch.Restart();
            }
        }

        Logger.LogInformation("Stopped Redis queue consume from {QueueName} after {TimeoutMs} ms of inactivity",
            queueName, timeoutMs);
    }

    // Keep polling while work is available. Leave the end of the idle window
    // available for a last read, subject to the thread's scheduling delay.
    private static void PauseAfterEmptyRead(Stopwatch stopwatch, int timeoutMs, int interval)
    {
        if (interval == 0)
            return;
        var remaining = timeoutMs - stopwatch.ElapsedMilliseconds - 1;
        if (remaining > 0)
            Thread.Sleep((int)Math.Min(interval, remaining));
    }

    private static DetailedData<byte[]> Deserialize(RedisValue value) =>
        JsonSerializer.Deserialize<DetailedData<byte[]>>((byte[])value!)!;
}

