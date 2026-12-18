using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using LeveMammet;

/// <summary>
/// --prices: the stale count the plugin shows (PriceAge.Check on the priced rows) must pick exactly the items the
/// market mammet fetches (MarketMammet.Stale on its fetch times), at several clock times and hot sets.
/// </summary>
public static class PriceCheck
{
    public static int Run(string scored, string fixtures)
    {
        var doc = JsonSerializer.Deserialize<PlanDoc>(File.ReadAllText(scored))!;
        var store = MarketStore.Load(fixtures);
        var items = doc.Rows.Where(r => r.Kind == "Tradecraft" && r.ItemId > 0).Select(r => r.ItemId!.Value).ToHashSet();
        var newest = doc.Rows.Where(r => r.Fetched != null).Select(r => r.Fetched!.Value).DefaultIfEmpty(0).Max();
        var hotSets = new[]
        {
            new HashSet<uint>(),
            doc.Spam.Select(id => doc.Rows.First(r => r.Id == id).ItemId ?? 0).Where(i => i > 0).ToHashSet(),
            items.Take(200).ToHashSet(),
        };
        var offsets = new[] { 60.0, 5 * 3600, 3 * 86400 - 60, 3 * 86400 + 60, 11 * 86400 };
        int bad = 0, cases = 0;
        foreach (var hot in hotSets)
        foreach (var off in offsets)
        {
            var now = newest + (long)off;
            var shown = PriceAge.Check(doc.Rows, hot, DateTimeOffset.FromUnixTimeSeconds(now), 3, 4);
            var fetch = PriceAge.StaleItems(store.Fetched["dc"], items, hot, now, 3, 4).ToHashSet();
            var same = fetch.SetEquals(shown.StaleIds);
            cases++;
            if (!same) bad++;
            Console.WriteLine($"{(same ? "OK " : "BAD")} hot {hot.Count,3}, +{off / 3600,6:0.#} h: shown {shown.Stale,4} stale of {shown.Items}, fetched {fetch.Count,4}");
        }
        Console.WriteLine($"{cases - bad}/{cases} cases identical");
        return bad == 0 ? 0 : 1;
    }
}
