using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using QaaS.Framework.SDK.Session.SessionDataObjects;

namespace QaaS.Runner.Sessions.Actions;

public abstract class Action : IDisposable
{
    protected readonly ILogger Logger;

    public Action(string name, ILogger logger)
    {
        Name = name;
        Logger = logger;
        Logger.LogDebug("Initialized action {ActionType} {ActionName}", GetType().Name, Name);
    }

    public string Name { get; init; }
    internal abstract InternalCommunicationData<object> Act();

    /// <summary>
    /// Executes the action through its asynchronous lifecycle when one is available.
    /// Synchronous actions keep their existing implementation through the default adapter.
    /// </summary>
    internal virtual Task<InternalCommunicationData<object>> ActAsync(
        CancellationToken cancellationToken = default
    ) => Task.FromResult(Act());

    /// <summary>
    /// Provides actions that support item-level failures with the session failure sink.
    /// </summary>
    internal virtual void SetFailureSink(
        ConcurrentBag<ActionFailure> actionFailures,
        string sessionName
    ) { }

    /// <summary>
    /// Releases action-owned resources after the session has finished using the action result.
    /// </summary>
    public virtual void Dispose()
    {
    }
}
