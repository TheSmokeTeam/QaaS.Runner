using System.Runtime.CompilerServices;
using QaaS.Framework.SDK.ConfigurationObjectFilters;
using QaaS.Framework.SDK.DataSourceObjects;
using QaaS.Framework.SDK.Session.SessionDataObjects;

[assembly: InternalsVisibleTo("QaaS.Runner.Sessions")]
[assembly: InternalsVisibleTo("QaaS.Runner.Assertions")]

namespace QaaS.Runner.Infrastructure;

internal static class Selection
{
    internal static IEnumerable<DataSource> Sources(
        IEnumerable<DataSource> items,
        string[]? patterns,
        string[]? names
    ) =>
        Select(
            items,
            patterns,
            names,
            RegexFilters.DataSource,
            static x => x.Name,
            "DataSource List"
        );

    internal static IEnumerable<SessionData> Sessions(
        IEnumerable<SessionData> items,
        string[]? patterns,
        string[]? names
    ) =>
        Select(
            items,
            patterns,
            names,
            RegexFilters.SessionData,
            static x => x.Name,
            "SessionData List"
        );

    private static IEnumerable<T> Select<T>(
        IEnumerable<T> items,
        string[]? patterns,
        string[]? names,
        Func<T, string, bool> regex,
        Func<T, string> key,
        string label
    )
        where T : class
    {
        ArgumentNullException.ThrowIfNull(items);
        // Validate each selector eagerly, preserving pattern priority and match order.
        // Defer Union as before. Generation can change DataSource equality.
        var byPattern = new List<T>();
        foreach (var pattern in patterns ?? [])
        {
            var before = byPattern.Count;
            foreach (var item in items)
                if (regex(item, pattern))
                    byPattern.Add(item);
            if (byPattern.Count == before)
                throw Missing(pattern, label);
        }

        var matches = new List<T>(names?.Length ?? 0);
        if (names is { Length: > 4 } && !names.Contains(null))
        {
            // Index only requested names. Keep all source objects for a duplicate name.
            var requested = new Dictionary<string, (T? First, List<T>? Others)>(
                names.Length,
                StringComparer.Ordinal
            );
            foreach (var name in names)
                requested.TryAdd(name, default);
            foreach (var item in items)
            {
                if (key(item) is not { } id || !requested.TryGetValue(id, out var bucket))
                    continue;
                if (bucket.First == null)
                    requested[id] = (item, null);
                else if (bucket.Others == null)
                    requested[id] = (bucket.First, [item]);
                else
                    bucket.Others.Add(item);
            }

            foreach (var name in names)
            {
                var (first, others) = requested[name];
                matches.Add(first ?? throw Missing(name, label));
                if (others != null)
                    matches.AddRange(others);
            }
        }
        else
        {
            foreach (var name in names ?? [])
            {
                var before = matches.Count;
                foreach (var item in items)
                    if (key(item) == name)
                        matches.Add(item);
                if (matches.Count == before)
                    throw Missing(name, label);
            }
        }
        return byPattern.Union(matches);
    }

    private static ArgumentException Missing(string value, string label) =>
        new($"Item {value} not found in {label}");
}
