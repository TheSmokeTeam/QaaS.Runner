using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using QaaS.Framework.SDK.ConfigurationObjectFilters;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Extensions;
using QaaS.Framework.SDK.Hooks.Probe;
using QaaS.Runner.Sessions.Actions.Probes;

namespace QaaS.Runner.Sessions.Tests.Actions.Probes;

[TestFixture]
public class SelectionContractTests
{
    private static Probe Make(string[] names, string[] patterns) =>
        new("p", "s", 0, Mock.Of<IProbe>(), names, patterns, NullLogger.Instance);

    [TestCase(1)]
    [TestCase(4)]
    [TestCase(5)]
    [TestCase(16)]
    public void Selection_preserves_pattern_priority_requested_order_and_distinct_object_order(
        int count
    )
    {
        var items = new List<DataSource>
        {
            new() { Name = "B" },
            new() { Name = "a" },
            new() { Name = "A" },
            new() { Name = "B", Lazy = true },
            new() { Name = "x" },
            new() { Name = "B" },
        };
        var names = Enumerable
            .Range(0, count)
            .Select(i => new[] { "B", "a", "x", "A" }[i % 4])
            .ToArray();
        string[] patterns = ["^A$", "^x$"];
        var snapshot = items.ToImmutableList();
        var expected = EnumerableExtensions
            .GetFilteredConfigurationObjectList(
                snapshot,
                patterns,
                RegexFilters.DataSource,
                "DataSource List"
            )
            .Union(
                EnumerableExtensions.GetFilteredConfigurationObjectList(
                    snapshot,
                    names,
                    NameFilters.DataSource,
                    "DataSource List"
                )
            )
            .ToList();
        using var probe = Make(names, patterns);
        probe.InitializeIterableSerializableSaveIterator([], items);
        Assert.That(probe.DataSources, Is.EqualTo(expected));
        for (int i = 0; i < expected.Count; i++)
            Assert.That(probe.DataSources[i], Is.SameAs(expected[i]));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Missing_selector_fails_in_preparation_in_original_order(bool missingPattern)
    {
        using var probe = Make(["x", "x", "X", "later", "x"], missingPattern ? ["^absent"] : []);
        var ex = Assert.Throws<ArgumentException>(() =>
            probe.InitializeIterableSerializableSaveIterator([], [new() { Name = "x" }])
        );
        Assert.That(
            ex!.Message,
            Is.EqualTo($"Item {(missingPattern ? "^absent" : "X")} not found in DataSource List")
        );
    }

    [Test]
    public void A_second_preparation_reads_the_new_sources()
    {
        using var probe = Make(["x", "x", "x", "x", "x"], []);
        var first = new DataSource { Name = "x" };
        var next = new DataSource { Name = "x" };
        probe.InitializeIterableSerializableSaveIterator([], [first]);
        probe.InitializeIterableSerializableSaveIterator([], [next]);
        Assert.That(probe.DataSources.Single(), Is.SameAs(next));
    }
}
