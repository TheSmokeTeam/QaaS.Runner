using System.Collections.Immutable;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Hooks.Assertion;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Runner.E2ETests.Generators;

namespace QaaS.Runner.E2ETests.Assertions;

public class TemporalEchoAssertion : BaseAssertion<object>
{
    internal static bool Verified { get; private set; }
    internal static string? ReportedFailure { get; private set; }

    public override bool Assert(
        IImmutableList<SessionData> sessions,
        IImmutableList<DataSource> sources
    )
    {
        var session = sessions.Single();
        if (session.SessionFailures.Count > 0)
        {
            Verified = false;
            ReportedFailure = string.Join(
                " ",
                session.SessionFailures.Select(f => f.Reason.Message)
            );
            AssertionMessage = ReportedFailure;
            return false;
        }
        var inputs = session.Inputs!.Single(input => input.Name == "echo").Data;
        var outputs = session.Outputs!.Single(output => output.Name == "echo").Data;
        var expectedInputs = new[]
        {
            TemporalInputs.Small,
            TemporalInputs.Large,
            TemporalInputs.Small,
            TemporalInputs.Large,
        };
        var sortedInputs = inputs.OrderBy(input => input.MetaData!.IoMatchIndex).ToArray();
        var ids = new HashSet<string>();
        Verified =
            sortedInputs.Select(input => input.Body).SequenceEqual(expectedInputs)
            && outputs
                .Select(output => output.MetaData!.IoMatchIndex)
                .SequenceEqual(new int?[] { 1, 0, 3, 2 })
            && outputs.All(output =>
            {
                var index = output.MetaData!.IoMatchIndex!.Value;
                var input = sortedInputs[index];
                var identity = output.MetaData.Temporal;
                return input.MetaData?.IoMatchIndex == index
                    && identity != null
                    && Guid.TryParse(identity.ActivityId, out _)
                    && !string.IsNullOrWhiteSpace(identity.RunId)
                    && ids.Add(identity.ActivityId)
                    && input.MetaData.Temporal == identity
                    && input.Timestamp != null
                    && output.Timestamp >= input.Timestamp
                    && Equals(output.Body, "dotnet:" + expectedInputs[index]);
            });
        AssertionMessage = Verified
            ? "Four full, correlated inline and offloaded echoes matched."
            : "Temporal identities, completion order, timestamps or decoded bodies differed.";
        return Verified;
    }
}
