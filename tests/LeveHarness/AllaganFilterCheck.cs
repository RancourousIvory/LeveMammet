using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using LeveMammet;
using Lumina;

/// <summary>
/// --allagan [out dir]: the retired-materials list from FFXIVCollect/game done leves and Allagan Tools' saved holdings,
/// minus submersible-part materials; then writes it twice into a copy of Allagan Tools' config and checks that only
/// the curated list changed.
/// </summary>
public static class AllaganFilterCheck
{
    public static int Run(GameData gd, LeveData data, ISheets sheets, string fixtures, string atDir, string outDir)
    {
        var recipes = new RecipeData(sheets);
        var done = MaterialCheck.ReadDone(Path.Combine(fixtures, "game_done.json"));
        var (heldBy, heldAt) = MaterialCheck.ReadAllagan(atDir);
        int Held(uint i) => heldBy.TryGetValue(i, out var h) ? h.Bags + h.Saddle + h.Retainers : 0;
        var trade = data.Leves.Where(l => l.Kind == LeveKind.Trade && l.TurnInItem != 0).ToList();
        int bad = 0;
        var subs = AllaganFilter.SubmarineMaterials(sheets, recipes);
        var medicine = AllaganFilter.NeverList(sheets);
        var food = AllaganFilter.FoodMaterials(recipes);
        var keep = subs.Concat(medicine).Concat(food).ToHashSet();
        var missingFood = AllaganFilter.TopFoods.Where(f => recipes.Name(f.Id) != f.Name).ToList();
        if (missingFood.Count > 0) bad++;
        Console.WriteLine($"{(missingFood.Count == 0 ? "OK " : "BAD")} top foods: {AllaganFilter.TopFoods.Length} named as in the game ({string.Join(", ", missingFood.Select(f => $"{f.Id} is {recipes.Name(f.Id)}, not {f.Name}"))}); " +
                          $"{food.Count} items with their ingredients");

        var supplies = AllaganFilter.SubmarineSupplies.Concat(new uint[] { 10335, 10386 }).Select(i => $"{recipes.Name(i)} {(subs.Contains(i) ? "in" : "OUT")}");
        Console.WriteLine($"  repair materials, tanks and what they're made of: {string.Join(", ", supplies)}");
        if (!AllaganFilter.SubmarineSupplies.All(subs.Contains)) bad++;
        Console.WriteLine($"Submersible parts: {subs.Count} items in their trees (supply items and everything they're crafted from)");
        foreach (var large in new[] { true, false })
        {
            var idx = MaterialIndex.Build(recipes, trade.Where(l => large || !l.Large), l => !done.Contains(l.Id), _ => 1, _ => 100);
            var noSubs = AllaganFilter.Retired(idx, Held, new HashSet<uint>(), recipes.Name);
            var list = AllaganFilter.Retired(idx, Held, keep, recipes.Name);
            var drafts = noSubs.Where(r => medicine.Contains(r.ItemId)).ToList();
            Console.WriteLine($"  medicine kept off: {drafts.Count} ({string.Join(", ", drafts.Select(d => $"{d.Name} {d.Held}"))}); on the list: {list.Count(r => medicine.Contains(r.ItemId) || r.Name.Contains("Draught"))}");
            var kept = noSubs.Where(r => subs.Contains(r.ItemId)).ToList();
            var keptFood = noSubs.Where(r => food.Contains(r.ItemId)).ToList();
            Console.WriteLine($"  kept for top food: {keptFood.Count} ({string.Join(", ", keptFood.Select(k => $"{k.Name} {k.Held}"))})");
            Console.WriteLine($"{(large ? "(L) leves count as to do" : "(L) leves ignored")}: {list.Count} retired held items ({list.Sum(r => r.Held):N0} units); " +
                              $"{kept.Count} more retired but kept for submersible parts (e.g. {string.Join(", ", kept.Take(5).Select(k => k.Name))})");
            // Every listed item: held, no unfinished leve uses it, not a crystal, not in a submersible tree.
            var wrong = list.Count(r => idx.StillNeeded(r.ItemId) || MaterialIndex.IsCrystal(r.ItemId) || keep.Contains(r.ItemId) || r.Name.Contains("Draught") || Held(r.ItemId) <= 0);
            if (wrong > 0) bad++;
            Console.WriteLine($"  {(wrong == 0 ? "OK " : "BAD")} items breaking the rules: {wrong}; top: {string.Join(", ", list.Take(6).Select(r => $"{r.Name} {r.Held}"))}");
        }

        {
            var idx = MaterialIndex.Build(recipes, trade, l => !done.Contains(l.Id), _ => 1, _ => 100);
            var both = subs.Where(idx.Knows).ToList();
            Console.WriteLine($"Leve materials that submersible parts also use: {both.Count} ({both.Count(idx.StillNeeded)} still needed by leves, " +
                              $"{both.Count(i => Held(i) > 0)} held), e.g. {string.Join(", ", both.Take(8).Select(recipes.Name))}");
            var sample = subs.Take(12).Select(recipes.Name);
            Console.WriteLine($"  submersible tree sample: {string.Join(", ", sample)}");
        }
        // Config edit on a copy.
        var idxL = MaterialIndex.Build(recipes, trade, l => !done.Contains(l.Id), _ => 1, _ => 100);
        var items = AllaganFilter.Retired(idxL, Held, keep, recipes.Name);
        Directory.CreateDirectory(outDir);
        var cfg = Path.Combine(outDir, "InventoryTools.json");
        // Start from the real config without our list (a click in game may have added it already).
        var real = JsonNode.Parse(File.ReadAllText(Path.Combine(atDir, "InventoryTools.json")))!.AsObject();
        var fc = real["FilterConfigurations"]!.AsArray();
        foreach (var f in fc.OfType<JsonObject>().Where(f => (string?)f["Name"] == AllaganFilter.ListName).ToList())
            fc.Remove(f);
        File.WriteAllText(cfg, real.ToJsonString());
        var before = JsonNode.Parse(File.ReadAllText(cfg))!.AsObject();
        var r1 = AllaganFilter.WriteCuratedList(cfg, cfg + ".bak", items);
        var r2 = AllaganFilter.WriteCuratedList(cfg, cfg + ".bak", items.Take(10).ToList());
        var after = JsonNode.Parse(File.ReadAllText(cfg))!.AsObject();
        var bf = before["FilterConfigurations"]!.AsArray();
        var af = after["FilterConfigurations"]!.AsArray();
        var lists = af.OfType<JsonObject>().Where(f => (string?)f["Name"] == AllaganFilter.ListName).ToList();
        var othersSame = bf.Count == af.Count - 1 && bf.Select((f, i) => JsonNode.DeepEquals(f, af[i])).All(x => x);
        var rest = before.Where(kv => kv.Key != "FilterConfigurations").All(kv => JsonNode.DeepEquals(kv.Value, after[kv.Key]));
        var n = lists.Count == 1 ? lists[0]["CuratedItems"]!.AsArray().Count : -1;
        var saved = AllaganFilter.SavedItems(cfg);
        var keys = lists.Count == 1 ? string.Join(",", lists[0]["CuratedItems"]![0]!.AsObject().Select(kv => kv.Key)) : "";
        Console.WriteLine($"  item keys written: {keys}; read back {saved?.Count} ids, same as written: {saved?.SequenceEqual(items.Take(10).Select(i => i.ItemId))}");
        var ok = r1 == "added" && r2 == "updated" && lists.Count == 1 && n == 10 && othersSame && rest && File.Exists(cfg + ".bak")
                 && keys.StartsWith("iid,qty") && saved != null && saved.SequenceEqual(items.Take(10).Select(i => i.ItemId));
        if (!ok) bad++;
        Console.WriteLine($"{(ok ? "OK " : "BAD")} config edit: first write {r1}, second {r2}; lists named so: {lists.Count}, items {n} (10 expected); " +
                          $"other filters unchanged {othersSame}; other settings unchanged {rest}; columns {lists.FirstOrDefault()?["Columns"]?.AsArray().Count}");
        return bad == 0 ? 0 : 1;
    }
}
