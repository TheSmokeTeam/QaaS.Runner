using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using QaaS.Framework.Configurations;
using QaaS.Framework.Infrastructure;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.Extensions;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using Qaas.Mocker.CommunicationObjects.ConfigurationObjects.Command;
using QaaS.Runner.Infrastructure;
using QaaS.Runner.Sessions.Actions;
using QaaS.Runner.Sessions.ConfigurationObjects;
using QaaS.Runner.Sessions.Extensions;
using QaaS.Runner.Sessions.RuntimeOverrides;

namespace QaaS.Runner.Sessions.Actions.MockerCommands;

/// <summary>
/// Fluent builder for mocker command actions that validates command shape and creates the matching command runtime.
/// </summary>
public class MockerCommandBuilder : ICloneable<MockerCommandBuilder>
{
    public MockerCommandBuilder Clone() => BuilderCloner.DeepClone(this);

    [Required]
    [Description("The name of the mocker command")]
    public string? Name { get; internal set; }

    [
        DefaultValue((int)OrderedActions.MockerCommands),
        Description("The stage in which the Mocker Command runs at")
    ]
    public int Stage { get; internal set; } = (int)OrderedActions.MockerCommands;

    [Required]
    [Description("The name of the mocker server to interact with")]
    public string? ServerName { get; internal set; }

    [Required]
    [Description("The server controller redis API")]
    public RedisConfig? Redis { get; internal set; }

    [Required]
    [Description("The command action to commit")]
    public MockerCommandConfig? Command { get; internal set; }

    [Description("The duration the runner will try to request the mocker server instances")]
    [DefaultValue(3000)]
    public int RequestDurationMs { get; internal set; } = 3000;

    [Description(
        "Time to wait for all instance discovery replies on each attempt. Defaults to RequestDurationMs. A shorter window can exclude slow instances without reducing the command timeout."
    )]
    [Range(1, int.MaxValue)]
    [DefaultValue(null)]
    public int? DiscoveryDurationMs { get; internal set; }

    [Description(
        "The amount of retries the runner will try to request the mocker server instances"
    )]
    [DefaultValue(3)]
    public int RequestRetries { get; internal set; } = 3;

    /// <summary>
    /// Sets the name used for the current Runner mocker command builder instance.
    /// </summary>
    /// <remarks>
    /// Use this method when working with the documented Runner mocker command builder API surface in code. The change is stored on the current builder instance and is consumed by later build, validation, or execution steps.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Mocker Commands" />
    public MockerCommandBuilder Named(string name)
    {
        Name = name;
        return this;
    }

    /// <summary>
    /// Sets the stage used by the current Runner mocker command builder instance.
    /// </summary>
    /// <remarks>
    /// Use this method when working with the documented Runner mocker command builder API surface in code. The change is stored on the current builder instance and is consumed by later build, validation, or execution steps.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Mocker Commands" />
    public MockerCommandBuilder AtStage(int stage)
    {
        Stage = stage;
        return this;
    }

    /// <summary>
    /// Configures server name on the current Runner mocker command builder instance.
    /// </summary>
    /// <remarks>
    /// Use this method when working with the documented Runner mocker command builder API surface in code. The change is stored on the current builder instance and is consumed by later build, validation, or execution steps.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Mocker Commands" />
    public MockerCommandBuilder WithServerName(string serverName)
    {
        ServerName = serverName;
        return this;
    }

    /// <summary>
    /// Configures redis on the current Runner mocker command builder instance.
    /// </summary>
    /// <remarks>
    /// Use this method when working with the documented Runner mocker command builder API surface in code. The change is stored on the current builder instance and is consumed by later build, validation, or execution steps.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Mocker Commands" />
    public MockerCommandBuilder WithRedis(RedisConfig redis)
    {
        Redis = redis;
        return this;
    }

    /// <summary>
    /// Configures request duration ms on the current Runner mocker command builder instance.
    /// </summary>
    /// <remarks>
    /// Use this method when working with the documented Runner mocker command builder API surface in code. The change is stored on the current builder instance and is consumed by later build, validation, or execution steps.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Mocker Commands" />
    public MockerCommandBuilder WithRequestDurationMs(int requestDurationMs)
    {
        RequestDurationMs = requestDurationMs;
        return this;
    }

    /// <summary>
    /// Sets the discovery window for each ping attempt without changing the command timeout.
    /// </summary>
    /// <param name="discoveryDurationMs">
    /// A positive number of milliseconds, or null to use <see cref="RequestDurationMs"/>.
    /// </param>
    /// <qaas-docs group="Configuration as Code" subgroup="Mocker Commands" />
    public MockerCommandBuilder WithDiscoveryDurationMs(int? discoveryDurationMs)
    {
        DiscoveryDurationMs = discoveryDurationMs;
        return this;
    }

    /// <summary>
    /// Configures request retries on the current Runner mocker command builder instance.
    /// </summary>
    /// <remarks>
    /// Use this method when working with the documented Runner mocker command builder API surface in code. The change is stored on the current builder instance and is consumed by later build, validation, or execution steps.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Mocker Commands" />
    public MockerCommandBuilder WithRequestRetries(int requestRetries)
    {
        RequestRetries = requestRetries;
        return this;
    }

    /// <summary>
    /// Sets the configuration currently stored on the Runner mocker command builder instance.
    /// </summary>
    /// <remarks>
    /// Use this method when working with the documented Runner mocker command builder API surface in code. The change is stored on the current builder instance and is consumed by later build, validation, or execution steps.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Mocker Commands" />
    public MockerCommandBuilder Configure(MockerCommandConfig command)
    {
        Command = command;
        return this;
    }

    /// <summary>
    /// Updates the configuration currently stored on the Runner mocker command builder instance.
    /// </summary>
    /// <remarks>
    /// Use this method when working with the documented Runner mocker command builder API surface in code. The change is stored on the current builder instance and is consumed by later build, validation, or execution steps.
    /// </remarks>
    /// <qaas-docs group="Configuration as Code" subgroup="Mocker Commands" />
    public MockerCommandBuilder UpdateConfiguration(object configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var currentConfig = Command;
        if (configuration is MockerCommandConfig typedConfiguration)
        {
            Command =
                currentConfig == null
                    ? typedConfiguration
                    : currentConfig.UpdateConfiguration(typedConfiguration);
            return this;
        }

        currentConfig ??= new MockerCommandConfig();
        Command = currentConfig.UpdateConfiguration(configuration);
        return this;
    }

    /// <summary>
    /// Builds the configured mocker command type and writes recoverable build failures to <paramref name="actionFailures"/>.
    /// </summary>
    internal StagedAction? Build(
        InternalContext context,
        IList<ActionFailure> actionFailures,
        string sessionName
    )
    {
        object? type = null;
        try
        {
            if (Command == null)
                throw new InvalidOperationException(
                    $"Missing command configuration in Mocker Command {Name}"
                );

            var supportedCommands = new List<object?>
            {
                Command.ChangeActionStub,
                Command.TriggerAction,
                Command.Consume,
            };
            type =
                supportedCommands.FirstOrDefault(configuredType => configuredType != null)
                ?? throw new InvalidOperationException(
                    $"Missing supported type in Mocker Command {Name}"
                );
            if (supportedCommands.Count(config => config != null) > 1)
            {
                var conflictingConfigs = supportedCommands
                    .Where(config => config != null)
                    .Select(config => config!.GetType().Name)
                    .ToArray();
                throw new InvalidOperationException(
                    $"Multiple configurations provided for Command '{Name}': {string.Join(", ", conflictingConfigs)}. "
                        + "Only one type is allowed at a time."
                );
            }
            if (DiscoveryDurationMs is <= 0)
                throw new ArgumentOutOfRangeException(nameof(DiscoveryDurationMs));
            if (Command.Consume is { PopBatchSize: <= 0 })
                throw new ArgumentOutOfRangeException(nameof(ConsumeCommandConfig.PopBatchSize));
            if (Command.Consume is { PollIntervalMs: < 0 })
                throw new ArgumentOutOfRangeException(nameof(ConsumeCommandConfig.PollIntervalMs));

            var commandTypeName = type.GetType().Name;
            context.Logger.LogDebugWithMetaData(
                "Started building MockerCommand of type {type}",
                context.GetMetaDataOrDefault(),
                new object?[] { commandTypeName }
            );

            var overrideRequest = new MockerCommandOverrideRequest(
                Name!,
                Stage,
                type,
                Command,
                Redis!,
                ServerName!,
                RequestDurationMs,
                RequestRetries,
                context.Logger
            );

            var action =
                context.GetSessionActionOverrides()?.MockerCommand?.Invoke(overrideRequest)
                ?? type switch
                {
                    ChangeActionStub => new ChangeActionStubMockerCommand(
                        Name!,
                        Stage,
                        Command.ChangeActionStub!,
                        Redis!,
                        ServerName!,
                        RequestDurationMs,
                        RequestRetries,
                        context.Logger
                    ),
                    Consume => new ConsumeMockerCommand(
                        Name!,
                        Stage,
                        Command.Consume!,
                        Redis!,
                        ServerName!,
                        RequestDurationMs,
                        RequestRetries,
                        context.Logger
                    ),
                    TriggerAction => new TriggerActionMockerCommand(
                        Name!,
                        Stage,
                        Command.TriggerAction!,
                        Redis!,
                        ServerName!,
                        RequestDurationMs,
                        RequestRetries,
                        context.Logger
                    ),
                    _ => throw new InvalidOperationException("Mocker command type not supported"),
                };
            if (action is MockerCommand command)
                command.DiscoveryDurationMs = DiscoveryDurationMs;
            return action;
        }
        catch (Exception e)
        {
            actionFailures.AppendActionFailure(
                e,
                sessionName,
                context.Logger,
                nameof(MockerCommand),
                Name!,
                type?.GetType().Name
            );
        }

        return null;
    }
}
