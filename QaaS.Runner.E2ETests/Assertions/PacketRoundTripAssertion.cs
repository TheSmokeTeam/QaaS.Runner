using System.Collections.Immutable;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Hooks.Assertion;
using QaaS.Framework.SDK.Session.SessionDataObjects;

namespace QaaS.Runner.E2ETests.Assertions;

/// <summary>Checks an isolated cable loopback with a nonmatching frame between two matching frames.</summary>
public sealed class PacketRoundTripAssertion : BaseAssertion<object>
{
    /// <inheritdoc />
    public override bool Assert(
        IImmutableList<SessionData> sessionDataList,
        IImmutableList<DataSource> dataSourceList
    )
    {
        var session = sessionDataList.Single();
        var tx = session.Inputs?.SingleOrDefault()?.Data ?? [];
        var rx = session.Outputs?.SingleOrDefault()?.Data ?? [];
        int[] matching = [0, 2, 3];
        AssertionTrace =
            $"Sent {tx.Count}, received {rx.Count}, action failures {session.SessionFailures.Count}.";
        AssertionMessage =
            "Expected the first matching frame and the remaining matching frames in fixture order.";
        if (session.SessionFailures.Count != 0 || tx.Count != 4 || rx.Count != matching.Length)
            return false;
        for (var i = 0; i < tx.Count; i++)
            if (
                tx[i].Body is not byte[] { Length: 60 } frame
                || frame[^1] != i
                || tx[i].MetaData?.Packet?.SequenceIndex != i
            )
                return false;
        for (var i = 0; i < rx.Count; i++)
        {
            var metadata = rx[i].MetaData?.Packet;
            if (
                rx[i].Body is not byte[] bytes
                || !bytes.SequenceEqual((byte[])tx[matching[i]].Body!)
                || metadata?.SequenceIndex != i
                || metadata.TimestampUtc == null
                || metadata.CapturedLength != bytes.Length
                || metadata.ProtocolMetadata?["l4.dst_port"] != "49001"
            )
                return false;
        }
        AssertionMessage = "Captured the first matching frame and both following matches in order.";
        return true;
    }
}
