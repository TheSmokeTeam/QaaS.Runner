using QaaS.Framework.SDK.Session.CommunicationDataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Runner.Sessions.Actions.Consumers;
using QaaS.Runner.Sessions.Actions.Publishers;

namespace QaaS.Runner.Sessions.Actions;

/// <summary>Pairs packet actions when Runner registers their live data for a session.</summary>
internal sealed record PacketCommunication : RunningCommunicationData<object>
{
    private readonly int _timeoutSeconds;
    private readonly IList<ActionFailure> _buildFailures;

    internal PacketCommunication(
        string name,
        int timeoutSeconds,
        IList<ActionFailure> buildFailures
    )
    {
        Name = name;
        _timeoutSeconds = timeoutSeconds;
        _buildFailures = buildFailures;
    }

    internal PacketStartup? Startup { get; private set; }

    internal static void Pair(RunningSessionData<object, object> session)
    {
        var publisher = Find(session.Inputs!);
        var consumer = Find(session.Outputs!);
        if (publisher == null || consumer == null)
            return;

        var timeout = TimeSpan.FromSeconds(publisher._timeoutSeconds + consumer._timeoutSeconds);
        publisher.Startup = consumer.Startup = new PacketStartup(timeout);
    }

    private static PacketCommunication? Find(IEnumerable<RunningCommunicationData<object>> actions)
    {
        var packets = actions.OfType<PacketCommunication>().ToArray();
        if (packets.Length > 1)
            throw new InvalidOperationException(
                "Use one Packet publisher and one Packet consumer per session."
            );
        return packets.SingleOrDefault();
    }

    internal void EnsureActionsBuilt()
    {
        // Runner omits failed actions from the session. A broken pair must not run as a standalone action.
        var failed = _buildFailures.FirstOrDefault(failure =>
            failure.ActionType is nameof(PacketPublisher) or nameof(PacketConsumer)
        );
        if (failed != null)
            throw new InvalidOperationException(
                $"Cannot start Packet because {failed.ActionType} '{failed.Name}' failed to build."
            );
    }
}
