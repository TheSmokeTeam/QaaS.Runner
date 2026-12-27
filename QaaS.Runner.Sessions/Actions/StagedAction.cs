using Microsoft.Extensions.Logging;
using QaaS.Framework.Policies;
using QaaS.Framework.Protocols.Protocols;
using QaaS.Framework.SDK.ConfigurationObjects;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.Session.DataObjects;

namespace QaaS.Runner.Sessions.Actions;

public abstract class StagedAction : Action
{
    protected readonly Policy? Policies;
    private IDisposable? _ownedProtocol;

    private long _processed;
    internal int? CaptureLimit { get; init; }

    // Claim one slot per completed message or transaction. In the default mode
    // neither the counter nor any additional synchronization is needed.
    internal bool CaptureNext() =>
        CaptureLimit is not { } limit || Interlocked.Increment(ref _processed) <= limit;

    internal void ReportCapture()
    {
        if (CaptureLimit is { } limit && Logger.IsEnabled(LogLevel.Information))
            Logger.LogInformation(
                "Action {ActionName} processed {ProcessedCount} item(s) and captured {CapturedCount}. CaptureLimit={CaptureLimit}",
                Name,
                _processed,
                Math.Min(limit, _processed),
                limit
            );
    }

    // Each built-in action owns its result lists. Only parallel workers and
    // direct calls to the extensibility hooks require synchronization.
    private protected static void Append<T>(ICollection<T> history, T item, bool synchronize)
    {
        if (synchronize)
        {
            lock (history)
                history.Add(item);
        }
        else
            history.Add(item);
    }

    // Factory overrides and public constructor arguments can be shared. Only the
    // builders assign this property for clients created by Runner itself.
    internal IDisposable? OwnedProtocol
    {
        init
        {
            _ownedProtocol = value;
            OwnsTransportRows =
                value is KafkaTopicProtocol or RabbitMqProtocol or SocketProtocol or S3Protocol;
        }
    }

    // These factory protocols return fresh rows per send or read. Other
    // implementations and injected clients retain their snapshot semantics.
    private protected bool OwnsTransportRows { get; private init; }

    /// <inheritdoc />
    public override void Dispose()
    {
        Interlocked.Exchange(ref _ownedProtocol, null)?.Dispose();
        base.Dispose();
    }

    // Apply a policy once per successful send or transaction. Workers share one
    // policy chain, including counters and rate limiters.
    private protected void ApplyPolicies()
    {
        if (Policies == null)
            return;
        lock (Policies)
        {
            if (!Policies.RunChain())
                throw new QaaS.Framework.Policies.Exceptions.StopActionException(
                    "Policy ruled to be stopped"
                );
        }
    }

    public int Stage { get; internal set; }

    public StagedAction(string name, int stage, Policy? policies, ILogger logger) : base(name, logger)
    {
        Name = name;
        Stage = stage;
        Policies = policies;
    }

    /// <summary>
    /// Exports the rcd to the InternalContext of the system so that other parts of qaas will be able to use
    /// the live data.
    /// </summary>
    /// <param name="context"></param>
    /// <param name="sessionName"> The running session name. It is used to save the rcd under the session in the context. </param>
    internal abstract void ExportRunningCommunicationData(InternalContext context, string sessionName);

    /// <summary>
    /// Logs given data to a rcd and CommunicationData object.
    /// Is used under the publisher action for example, for logging data after it was sent.
    /// </summary>
    /// <param name="actData"> Is used as the return value of a communicaiton object that holds all the data sent, consumed, etc... </param>
    /// <param name="itemBeforeSerialization"> The raw item that was pub/subbed before it was serialized </param>
    /// <param name="saveAt">Save at input, output or none of the data store lists </param>
    protected internal abstract void LogData(InternalCommunicationData<object> actData,
        DetailedData<object> itemBeforeSerialization, InputOutputState? saveAt = null);
}