using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using LeveMammet;

/// <summary>
/// --parity: the plugin's Scorer against leve-plan's retired update.py on the same files (fixtures: prices, vendor
/// prices and fetch times; game_done.json's locked leves; plan_update_py.json is update.py's output on them). Every plan.json row field the plugin uses must match,
/// and the gil list must be the same leves in the same order. Then the game's own vendor prices (GilShopItem +
/// Item.PriceMid) against XIVAPI's vendors.json, which the plugin will use instead.
/// </summary>
public static class ParityCheck
{
    public static int Run(LeveData data, ISheets sheets, string planDir)
    {
        var dataDir = planDir;
        var market = MarketStore.Load(dataDir);
        var xivVendors = JsonDocument.Parse(File.ReadAllText(Path.Combine(dataDir, "vendors.json"))).RootElement
            .EnumerateObject().ToDictionary(p => uint.Parse(p.Name), p => p.Value.GetInt32());
        var done = JsonDocument.Parse(File.ReadAllText(Path.Combine(planDir, "game_done.json"))).RootElement.GetProperty("characters");
        var locked = done.EnumerateObject().First().Value.TryGetProperty("locked", out var lk)
            ? lk.EnumerateArray().Select(e => e.GetUInt32()).ToHashSet() : new HashSet<uint>();
        var py = JsonSerializer.Deserialize<PlanDoc>(File.ReadAllText(Path.Combine(planDir, "plan_update_py.json")))!;
        var cs = Scorer.Score(data, market, xivVendors, locked, py.Meta.DataCenter, py.Meta.Home, DateTimeOffset.UtcNow);

        var pyById = py.Rows.ToDictionary(r => r.Id);
        var csById = cs.Rows.ToDictionary(r => r.Id);
        var fields = new (string Name, Func<PlanRow, object?> Get)[]
        {
            ("k", r => r.Kind), ("gil", r => r.Gil), ("cost", r => r.Cost), ("t", r => r.TurnIns), ("iid", r => r.ItemId), ("it", r => r.Item),
            ("q", r => r.Qty), ("m", r => r.Mode), ("u", r => r.UnitCost), ("w", r => r.BuyWorld), ("uh", r => r.HomeUnitCost),
            ("net", r => r.Net), ("gross", r => r.Gross), ("npa", r => r.NetPerAllowance), ("gpa", r => r.GrossPerAllowance),
            ("v", r => r.Velocity), ("craft", r => r.CraftIt), ("xt", r => r.ExtraTurnIns), ("f", r => r.Fetched),
            ("up", r => r.Uploaded), ("uph", r => r.UploadedHome), ("vp", r => r.VendorPrice), ("src", r => r.Source),
            ("who", r => r.Who), ("loc", r => r.Location),
        };
        var diffs = new Dictionary<string, List<string>>();
        int compared = 0;
        foreach (var (id, p) in pyById)
        {
            if (!csById.TryGetValue(id, out var c))
            {
                Add(diffs, "missing", $"{id} {p.Name}");
                continue;
            }
            compared++;
            foreach (var (name, get) in fields)
            {
                var a = get(p);
                var b = get(c);
                if (!Equals(Norm(a), Norm(b)))
                    Add(diffs, name, $"{id} {p.Name}: update.py {a ?? "null"} / plugin {b ?? "null"}");
            }
        }
        foreach (var id in csById.Keys.Except(pyById.Keys))
            Add(diffs, "extra", $"{id} {csById[id].Name}");

        Console.WriteLine($"rows: {py.Rows.Count} update.py, {cs.Rows.Count} plugin, {compared} compared on {fields.Length} fields");
        foreach (var (name, list) in diffs.OrderByDescending(d => d.Value.Count))
            Console.WriteLine($"  {name,-7} {list.Count,4} differ, e.g. {string.Join(" | ", list.Take(3))}");
        if (diffs.Count == 0)
            Console.WriteLine("  every field of every row identical");
        var spamSame = py.Spam.SequenceEqual(cs.Spam);
        Console.WriteLine($"gil list: {(spamSame ? "identical" : "DIFFERENT")} ({string.Join(",", cs.Spam)})");
        Console.WriteLine($"meta prices: update.py {py.Meta.PricesAt:u} / plugin {cs.Meta.PricesAt:u}; newest {py.Meta.PricesNewest:u} / {cs.Meta.PricesNewest:u}");

        // The plugin's own vendor prices, from the game, against XIVAPI's.
        var game = VendorIndex.GilShopPrices(sheets);
        var turnIns = data.Leves.Where(l => l.TurnInItem != 0).Select(l => l.TurnInItem).ToHashSet();
        var mine = game.Where(kv => turnIns.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        var priceDiff = mine.Where(kv => xivVendors.TryGetValue(kv.Key, out var x) && x != kv.Value).ToList();
        Console.WriteLine($"vendor prices: game {mine.Count} turn-in items, XIVAPI {xivVendors.Count}; only game {mine.Keys.Except(xivVendors.Keys).Count()}, " +
                          $"only XIVAPI {xivVendors.Keys.Except(mine.Keys).Count()}, price differs {priceDiff.Count}");
        var csGame = Scorer.Score(data, market, mine, locked, py.Meta.DataCenter, py.Meta.Home, DateTimeOffset.UtcNow);
        var changed = csGame.Rows.Where(r => csById[r.Id].Source != r.Source || csById[r.Id].NetPerAllowance != r.NetPerAllowance).ToList();
        Console.WriteLine($"  scoring with the game's vendor prices instead changes {changed.Count} rows" +
                          (changed.Count > 0 ? $", e.g. {string.Join(" | ", changed.Take(3).Select(r => $"{r.Name}: {csById[r.Id].Source} {csById[r.Id].NetPerAllowance} -> {r.Source} {r.NetPerAllowance}"))}" : ""));
        return diffs.Count == 0 && spamSame ? 0 : 1;
    }

    private static object? Norm(object? v) => v switch
    {
        string s when s.Length == 0 => null,
        double d => Math.Round(d, 3),
        _ => v,
    };

    private static void Add(Dictionary<string, List<string>> d, string k, string v)
    {
        if (!d.TryGetValue(k, out var l))
            d[k] = l = new List<string>();
        l.Add(v);
    }
}
