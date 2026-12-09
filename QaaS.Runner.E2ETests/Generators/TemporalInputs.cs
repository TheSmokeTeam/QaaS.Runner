using System.Collections.Immutable;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Hooks.Generator;
using QaaS.Framework.SDK.Session.DataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects.RunningSessionsObjects;

namespace QaaS.Runner.E2ETests.Generators;

public class TemporalInputs : BaseGenerator<object>
{
    internal const string Small = "inline";
    internal static readonly string Large = new('x', 3 * 1024 * 1024);
    internal static IRunningSessions RunningSessions { get; private set; } = null!;

    public override IEnumerable<Data<object>> Generate(
        IImmutableList<SessionData> sessions,
        IImmutableList<DataSource> sources
    )
    {
        RunningSessions = Context.CurrentRunningSessions;
        yield return new Data<object> { Body = Small };
        yield return new Data<object> { Body = Large };
    }
}
