using System.Collections.Immutable;
using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Hooks.Assertion;
using QaaS.Framework.SDK.Session.SessionDataObjects;
using QaaS.Runner.Assertions.LinkBuilders;
using QaaS.Runner.Assertions.Reporters.Allure;
using QaaS.Runner.Assertions.Reporters.ReportPortal;
using QaaS.Runner.Infrastructure;

namespace QaaS.Runner.Assertions.AssertionObjects;

public class Assertion
{
    public string Name { get; set; } = string.Empty;

    public string AssertionName { get; set; } = string.Empty;

    public IAssertion AssertionHook { get; set; } = default!;

    public IList<AssertionStatus> StatusesToReport { get; set; } = [];

    public IConfiguration AssertionConfiguration { get; set; } = new ConfigurationBuilder().Build();

    public List<BaseLink>? Links { get; set; }

    /// <summary>
    /// Reporter implementation types that should receive this assertion result.
    /// </summary>
    public IList<Type> ReporterTypes { get; set; } =
    [typeof(AllureReporter), typeof(ReportPortalReporter)];

    public bool SaveSessionData { get; set; }

    public bool SaveLogs { get; set; }

    public bool SaveAttachments { get; set; }

    public bool SaveTemplate { get; set; }

    public bool DisplayTrace { get; set; }

    public AssertionSeverity? Severity { get; set; }

    /// <summary>
    ///     All Session data that might be relevant to the session according to its configuration
    /// </summary>
    public IImmutableList<SessionData> SessionDataList { get; set; } = null!;

    /// <summary>
    ///     All data that might be relevant to the session according to its configuration
    /// </summary>
    public IImmutableList<DataSource>? DataSourceList { get; set; }

    public string[]? _dataSourceNames { get; set; }
    public string[]? _dataSourcePatterns { get; set; }
    public string[]? _sessionNames { get; set; }
    public string[]? _sessionPatterns { get; set; }

    public virtual AssertionResult Execute(
        IImmutableList<SessionData?> sessionDataList,
        IImmutableList<DataSource>? dataSourceList
    )
    {
        var nonNullSessionDataList = sessionDataList
            .Where(sessionData => sessionData != null)
            .Select(sd => sd!)
            .ToList();
        var availableDataSources = dataSourceList ?? ImmutableList<DataSource>.Empty;

        // Set assertion's dataSources and sessions based on provided names & patterns
        DataSourceList = Selection
            .Sources(availableDataSources, _dataSourcePatterns, _dataSourceNames)
            .ToImmutableList();
        SessionDataList = Selection
            .Sessions(nonNullSessionDataList, _sessionPatterns, _sessionNames)
            .ToImmutableList();

        var sessionTimesList = SessionDataList
            .Select(s => new KeyValuePair<DateTime, DateTime>(s.UtcStartTime, s.UtcEndTime))
            .ToList();

        AssertionStatus assertionStatus;
        Exception? brokenAssertionStringException = null;
        var stopwatch = new Stopwatch();
        stopwatch.Start();
        try
        {
            var assertionBooleanResult = AssertionHook.Assert(
                SessionDataList,
                DataSourceList ?? ImmutableList<DataSource>.Empty
            );

            // Initialized AssertionStatus overrides Assertion return value
            assertionStatus =
                AssertionHook.AssertionStatus
                ?? (assertionBooleanResult ? AssertionStatus.Passed : AssertionStatus.Failed);
        }
        catch (Exception e)
        {
            brokenAssertionStringException = e;
            assertionStatus = AssertionStatus.Broken;
        }

        stopwatch.Stop();

        var testDuration =
            stopwatch.ElapsedMilliseconds
            + SessionDataList.Sum(s => (long)(s.UtcEndTime - s.UtcStartTime).TotalMilliseconds);

        // if any failures, mark as flaky
        var flaky = SessionDataList.Any(sessionData => sessionData.SessionFailures.Count > 0);

        return new AssertionResult
        {
            Assertion = this,
            AssertionStatus = assertionStatus,
            BrokenAssertionException = brokenAssertionStringException,
            TestDurationMs = testDuration,
            Links = Links?.Select(link => link.GetLink(sessionTimesList)),
            Flaky = new Flaky
            {
                IsFlaky = flaky,
                FlakinessReasons = SessionDataList
                    .Select(sessionData => new KeyValuePair<string, List<ActionFailure>>(
                        sessionData.Name,
                        ActionFailureNormalizer.Normalize(sessionData.SessionFailures)
                    ))
                    .ToList(),
            },
        };
    }
}
