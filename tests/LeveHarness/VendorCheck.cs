using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using LeveMammet;

/// <summary>
/// --vendors: the plugin's vendor index (local game files) against update.py's vendors.json (XIVAPI's GilShopItem
/// search). Items XIVAPI says a gil shop sells but the plugin can't place at an NPC are listed: those shops have no
/// NPC standing anywhere (events, retired content), so "buy from a vendor" would send you nowhere.
/// </summary>
public static class VendorCheck
{
    public static int Run(ISheets sheets, string planData)
    {
        var v = new VendorIndex(sheets);
        var xiv = JsonDocument.Parse(File.ReadAllText(Path.Combine(planData, "vendors.json"))).RootElement
            .EnumerateObject().ToDictionary(p => uint.Parse(p.Name), p => p.Value.GetInt32());
        var plan = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "scored.json"))).RootElement.GetProperty("rows")
            .EnumerateArray().Where(r => r.TryGetProperty("iid", out var i) && i.ValueKind == JsonValueKind.Number)
            .GroupBy(r => r.GetProperty("iid").GetUInt32()).ToDictionary(g => g.Key, g => g.First());
        var turnIns = plan.Keys.ToHashSet();
        var placed = xiv.Keys.Where(i => v.For(i).Any(s => s.HasLocation)).ToList();
        var unplaced = xiv.Keys.Where(i => !v.For(i).Any(s => s.HasLocation)).ToList();
        var onlyPlugin = turnIns.Where(i => v.For(i).Count > 0 && !xiv.ContainsKey(i)).ToList();
        Console.WriteLine($"vendors.json (XIVAPI): {xiv.Count} turn-in items sold in gil shops; plugin places {placed.Count} at an NPC, {unplaced.Count} not; " +
                          $"plugin finds {onlyPlugin.Count} more that XIVAPI doesn't list");
        string Name(uint i) => plan.TryGetValue(i, out var r) ? r.GetProperty("it").GetString() ?? "" : i.ToString();
        bool Chosen(uint i) => plan.TryGetValue(i, out var r) && r.TryGetProperty("src", out var s) && s.GetString() == "vendor";
        Console.WriteLine($"  not placed (plan buys {unplaced.Count(Chosen)} of them from a vendor): " + string.Join("; ", unplaced.Take(12).Select(i => $"{Name(i)} {xiv[i]}")));
        var noSpot = unplaced.Where(i => v.NpcWithoutSpot.Contains(i)).ToList();
        var noNpc = unplaced.Where(i => !v.NpcWithoutSpot.Contains(i) && v.ShopWithoutNpc.Contains(i)).ToList();
        Console.WriteLine($"  of those: {noSpot.Count} have an NPC with no position in the Level sheet ({string.Join(", ", noSpot.Take(5).Select(Name))}); " +
                          $"{noNpc.Count} are in shops no NPC opens by the routes followed ({string.Join(", ", noNpc.Take(5).Select(Name))}); {unplaced.Count - noSpot.Count - noNpc.Count} other");
        Console.WriteLine("  NPCs without a Level position: " + string.Join(", ", noSpot.SelectMany(i => v.For(i)).Select(s => s.Npc).Distinct().Take(15)));
        Console.WriteLine("  plan buys from a vendor with no mapped NPC, sold by: " + string.Join(", ",
            unplaced.Where(Chosen).SelectMany(i => v.For(i).Select(s => s.Npc).Distinct()).GroupBy(n => n).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}")));
        Console.WriteLine($"  unreachable items the plan buys from a vendor: {string.Join(", ", noNpc.Where(Chosen).Select(Name))}");
        Console.WriteLine("  only in the plugin: " + string.Join("; ", onlyPlugin.Take(8).Select(Name)));
        foreach (var id in new uint[] { 2147, 2149, 5057 }.Concat(plan.Keys.Where(Chosen).Take(4)))
            Console.WriteLine($"  {Name(id)}: vendor {(xiv.TryGetValue(id, out var p) ? p : 0)} gil; {v.For(id).Count} NPCs, e.g. {string.Join(" | ", v.For(id).Take(3))}");
        return 0;
    }
}
