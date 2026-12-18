using System;
using System.Collections.Generic;
using System.Linq;

namespace LeveMammet;

/// <summary>What the plan's prices look like right now, per item (pure, so the harness can test it).</summary>
public sealed record PriceAge(int Items, int Stale, int HotStale, DateTimeOffset? Oldest, DateTimeOffset? Newest,
    IReadOnlyList<uint> StaleIds)
{
    public bool Due => Stale > 0;

    /// <summary>Items whose last fetch on a market is too old: the list the market mammet fetches.</summary>
    public static List<uint> StaleItems(IReadOnlyDictionary<string, double> fetched, IEnumerable<uint> items, IReadOnlySet<uint> hot,
        double nowUnix, double maxAgeDays, double hotHours) =>
        items.Where(i => nowUnix - fetched.GetValueOrDefault(i.ToString()) > (hot.Contains(i) ? hotHours * 3600 : maxAgeDays * 86400)).ToList();

    /// <summary>
    /// An item is stale when its last Universalis fetch (row "f") is older than <paramref name="maxAgeDays"/>, or
    /// <paramref name="hotHours"/> for <paramref name="hot"/> items (today's leves, the buy list, the gil list).
    /// Rows without a fetch time count as stale. Same rule as <see cref="StaleItems"/>, which picks what to fetch.
    /// </summary>
    public static PriceAge Check(IEnumerable<PlanRow> rows, IReadOnlySet<uint> hot, DateTimeOffset now,
        double maxAgeDays, double hotHours)
    {
        // Only tradecraft turn-ins are priced (fieldcraft ones are gathered, not bought).
        var items = rows.Where(r => r.ItemId is > 0 && r.Kind == "Tradecraft")
            .GroupBy(r => r.ItemId!.Value)
            .Select(g => (Id: g.Key, F: g.Max(r => r.Fetched)))
            .ToList();
        int stale = 0, hotStale = 0;
        var ids = new List<uint>();
        foreach (var (id, f) in items)
        {
            var limit = hot.Contains(id) ? TimeSpan.FromHours(hotHours) : TimeSpan.FromDays(maxAgeDays);
            var at = f is { } s ? DateTimeOffset.FromUnixTimeSeconds(s) : DateTimeOffset.MinValue;
            if (now - at > limit)
            {
                stale++;
                ids.Add(id);
                if (hot.Contains(id))
                    hotStale++;
            }
        }
        var times = items.Where(i => i.F != null).Select(i => DateTimeOffset.FromUnixTimeSeconds(i.F!.Value)).ToList();
        return new PriceAge(items.Count, stale, hotStale, times.Count > 0 ? times.Min() : null, times.Count > 0 ? times.Max() : null,
            ids);
    }
}
