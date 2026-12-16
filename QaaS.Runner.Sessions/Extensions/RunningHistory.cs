using Live = QaaS.Framework.SDK.Session.CommunicationDataObjects.RunningCommunicationData<object>;
using Row = QaaS.Framework.SDK.Session.DataObjects.DetailedData<object>;

namespace QaaS.Runner.Sessions.Extensions;

/// <summary>
/// Keeps notifications and replay data in sync. Bind once so a Runner built
/// against the previous SDK can also use indexed live reads when available.
/// </summary>
internal static class RunningHistory
{
    internal static readonly Action<Live, Row?> Record =
        typeof(Live).GetMethod("Record", [typeof(Row)])?.CreateDelegate<Action<Live, Row?>>()
        ?? Append;

    // CompleteRecording lets the SDK keep one copy until a live reader
    // or hook requests the two independently mutable collections.
    internal static readonly Action<Live> Complete =
        typeof(Live).GetMethod("CompleteRecording", Type.EmptyTypes)?.CreateDelegate<Action<Live>>()
        ?? (static live => live.Data.CompleteAdding());

    private static void Append(Live live, Row? row)
    {
        live.Data.Add(row);
        live.Queue.Enqueue(row);
    }
}
