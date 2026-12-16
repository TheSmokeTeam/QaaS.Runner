using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Runner.Infrastructure;
using QaaS.Runner.Sessions.Actions;
using QaaS.Runner.Sessions.Actions.Probes;
using QaaS.Runner.Sessions.Actions.Publishers;
using QaaS.Runner.Sessions.Actions.Transactions;
using QaaS.Runner.Sessions.Extensions;
using Action = QaaS.Runner.Sessions.Actions.Action;


namespace QaaS.Runner.Sessions.Session;

/// <summary>
/// Represents an ordered execution stage within a session.
/// </summary>
public class Stage
{
    private readonly ConcurrentBag<ActionFailure> _actionFailures;
    private readonly InternalContext _context;
    private readonly string _sessionName;
    private readonly int _stage;

    public Stage(InternalContext context, ConcurrentBag<ActionFailure> actionFailures, string sessionName, int stage,
        int? sleepBeforeMilliseconds = 0, int? sleepAfterMilliseconds = 2000)
    {
        _stage = stage;
        _context = context;
        _actionFailures = actionFailures;
        SleepBeforeMilliseconds = sleepBeforeMilliseconds;
        SleepAfterMilliseconds = sleepAfterMilliseconds;
        _sessionName = sessionName;
    }

    private List<StagedAction> Actions { get; set; } = [];
    private int? SleepBeforeMilliseconds { get; }
    private int? SleepAfterMilliseconds { get; }

    public void AddCommunication(StagedAction stagedAction)
    {
        Actions.Add(stagedAction);
    }


    public void ExportRunningCommunicationData()
    {
        foreach (var communication in Actions)
            communication.ExportRunningCommunicationData(_context, _sessionName);
    }

    public void PrepareActions(List<SessionData?> ranSessions, List<DataSource> dataSources)
    {
        foreach (var communication in Actions)
        {
            switch (communication)
            {
                case Publisher publisher:
                    publisher.InitializeIterableSerializableSaveIterator(ranSessions, dataSources);
                    break;
                case ChunkPublisher publisher:
                    publisher.InitializeIterableSerializableSaveIterator(ranSessions, dataSources);
                    break;
                case Transaction transaction:
                    transaction.InitializeIterableSerializableSaveIterator(ranSessions, dataSources);
                    break;
                case Probe probe:
                    probe.InitializeIterableSerializableSaveIterator(ranSessions, dataSources);
                    break;
            }
        }
    }

    /// <summary>
    /// Returns the staged actions that belong to this stage for lifecycle management.
    /// </summary>
    public IReadOnlyCollection<StagedAction> GetActions() => Actions;

    /// <summary>
    /// Starts all actions in the stage and returns the running action tasks.
    /// </summary>
    public async Task<IList<Task<Tuple<Action, InternalCommunicationData<object>>?>>> RunAsync()
    {
        if (SleepBeforeMilliseconds is > 0)
        {
            _context.Logger.LogDebug("Sleeping {WaitTimeMs} ms before session {SessionName} stage {StageNumber}",
                SleepBeforeMilliseconds, _sessionName, _stage);
            await Task.Delay((int)SleepBeforeMilliseconds);
        }
        _context.Logger.LogDebug(
            "Starting action stage {StageNumber} for session {SessionName} with {ActionCount} action(s)",
            _stage, _sessionName, Actions.Count);
        _context.AppendSessionLog(_sessionName,
            $"Starting action stage {_stage} for session {_sessionName} with {Actions.Count} action(s)");
        if (_context.Logger.IsEnabled(LogLevel.Debug))
            _context.Logger.LogDebug(
                "Session {SessionName} stage {StageNumber} actions: {ActionNames}",
                _sessionName,
                _stage,
                string.Join(
                    ", ",
                    Actions.Select(action => $"{action.GetType().Name}:{action.Name}")
                )
            );

        var stageTasks =
            Actions.Select(action =>
                SessionExtensions.CreateTaskFromAction(_context, action, _sessionName, _actionFailures)).ToList();
        var stageCompletionTask = Task.WhenAll(stageTasks);
        _ = stageCompletionTask.ContinueWith(_ =>
            {
                _context.Logger.LogDebug("Finished action stage {StageNumber} for session {SessionName}",
                    _stage, _sessionName);
                _context.AppendSessionLog(_sessionName, $"Finished action stage {_stage} for session {_sessionName}");
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        if (SleepAfterMilliseconds is > 0)
        {
            _context.Logger.LogDebug("Sleeping {WaitTimeMs} ms after session {SessionName} stage {StageNumber}",
                SleepAfterMilliseconds, _sessionName, _stage);
            await Task.Delay((int)SleepAfterMilliseconds);
        }

        return stageTasks;
    }
}
