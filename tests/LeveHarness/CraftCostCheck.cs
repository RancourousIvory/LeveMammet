using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using LeveMammet;

/// <summary>
/// --fetch-ingredients: fetches every recipe-tree ingredient's data-center prices into fixtures/ingredients.json (live).
/// --craft: scores every leve buying only (update.py's way) and with crafting priced from ingredients (held ones
/// free, from Allagan Tools' save file), then shows which leves switch to crafting and what that saves.
/// </summary>
public static class CraftCostCheck
{
    public static int Fetch(LeveData data, RecipeData recipes, string fixtures)
    {
        var tops = data.Leves.Where(l => l.Kind == LeveKind.Trade && l.TurnInItem != 0).Select(l => l.TurnInItem);
        var items = CraftCoster.TreeItems(recipes, tops).ToList();
        var api = new Universalis();
        var (got, _) = api.Fetch("Aether", items, System.Threading.CancellationToken.None);
        File.WriteAllText(Path.Combine(fixtures, "ingredients.json"), JsonSerializer.Serialize(got));
        Console.WriteLine($"{items.Count} ingredient items, {got.Count} priced, {api.Requests} requests, {api.Http429} 429s, {api.Errors.Count} errors");
        return 0;
    }

    public static int Run(LeveData data, RecipeData recipes, IReadOnlyDictionary<uint, int> vendors, string fixtures, IReadOnlyDictionary<uint, int> held)
    {
        var store = MarketStore.Load(fixtures);
        var ing = JsonSerializer.Deserialize<Dictionary<string, MarketItem>>(File.ReadAllText(Path.Combine(fixtures, "ingredients.json")))!;
        foreach (var (k, v) in ing)
            store.Dc.TryAdd(k, v);
        var now = DateTimeOffset.UtcNow;
        var buyOnly = Scorer.Score(data, store, vendors, null, "Primal", "Siren", now);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var coster = new CraftCoster(recipes, store, vendors, _ => 100, held);
        var craft = Scorer.Score(data, store, vendors, null, "Primal", "Siren", now, coster);
        var ms = sw.ElapsedMilliseconds;
        var noHeld = Scorer.Score(data, store, vendors, null, "Primal", "Siren", now,
            new CraftCoster(recipes, store, vendors, _ => 100, new Dictionary<uint, int>()));

        var before = buyOnly.Rows.Where(r => r.Kind == "Tradecraft" && r.ItemId != null).ToDictionary(r => r.Id);
        var rows = craft.Rows.Where(r => before.ContainsKey(r.Id)).ToList();
        var flips = rows.Where(r => r.Crafted).ToList();
        var bad = 0;
        // Sanity: a crafted row never nets less than buying it did; every row the old rule flagged has a price now.
        foreach (var r in flips)
            if (before[r.Id].Net is { } b && r.Net < b) { bad++; Console.WriteLine($"BAD {r.Name}: craft net {r.Net} < buy net {b}"); }
        var noPrice = rows.Count(r => r.Net == null);
        Console.WriteLine($"scored {rows.Count} tradecraft leves in {ms} ms with crafting priced ({held.Count} items held)");
        Console.WriteLine($"  craft cheaper than buying: {flips.Count} leves ({flips.Count(r => before[r.Id].Net == null)} had no buy price at all); " +
                          $"old rule flagged {before.Values.Count(r => r.CraftIt)}; no price either way: {noPrice}");
        var gain = flips.Where(r => before[r.Id].Net != null).Sum(r => (long)r.Net!.Value - before[r.Id].Net!.Value);
        Console.WriteLine($"  net gil gained over buying, all flipped leves once: {gain:N0}; uses held items on {flips.Count(r => r.HeldUsed > 0)} of them");
        var heldFlips = noHeld.Rows.Count(r => r.Crafted);
        Console.WriteLine($"  without counting held materials: {heldFlips} leves craft");
        Console.WriteLine($"  gil list before: {string.Join(",", buyOnly.Spam)}");
        Console.WriteLine($"  gil list after:  {string.Join(",", craft.Spam)}");
        foreach (var r in flips.OrderByDescending(r => (long)r.Net!.Value - (before[r.Id].Net ?? r.Net!.Value)).Take(8))
            Console.WriteLine($"  {r.Name} ({r.Item} x{r.Qty}): buy {Fmt(before[r.Id].UnitCost)} {before[r.Id].Mode} net {Fmt(before[r.Id].Net)} -> craft {r.UnitCost} {r.Mode}{(r.ExtraTurnIns > 0 ? $" +{r.ExtraTurnIns} repeats" : "")} net {r.Net:N0}, held {r.HeldUsed}");

        foreach (var name in new[] { "Big Brush, Big Dreams", "I Like Big Brush and I Cannot Lie" })
        {
            var l = data.Leves.First(x => x.Name == name);
            var r = craft.Rows.First(x => x.Id == l.Id);
            Console.WriteLine($"-- {name}: {r.Item}, gil {r.Gil}; buy {Fmt(r.BuyUnitCost)}, craft {Fmt(r.CraftUnitCost)} -> {r.Source} {r.Mode}, net {Fmt(before[l.Id].Net)} -> {Fmt(r.Net)}");
            var steps = new List<CraftStep>();
            coster.Craft(coster.TopRecipe(l.TurnInItem, l.ClassJobId)!, l.TurnInQty, new Dictionary<uint, int>(), steps);
            foreach (var s in steps)
                Console.WriteLine($"   {new string(' ', s.Depth * 2)}{s.How,-6} {s.Qty,3}x {recipes.Name(s.Item)}  {s.Cost:N0}{(s.World != null ? " on " + s.World : "")}");
        }
        // Artisan "+ prerequisites" follows the plan: Big Brush's Ginseng Lumber is bought (35 gil), so it's left out.
        {
            var l = data.Leves.First(x => x.Name == "Big Brush, Big Dreams");
            var needs = new List<CraftNeed> { new(l.TurnInItem, l.TurnInQty, false, l.ClassJobId, l.Name) };
            var steps = new List<CraftStep>();
            coster.Craft(coster.TopRecipe(l.TurnInItem, l.ClassJobId)!, l.TurnInQty, new Dictionary<uint, int>(), steps);
            var crafted = steps.Where(s => s.How == "craft" && s.Depth > 0).Select(s => s.Item).ToHashSet();
            var all = ArtisanPlan.Build(recipes, needs, _ => 100, (_, _) => 0, true);
            var plan = ArtisanPlan.Build(recipes, needs, _ => 100, (_, _) => 0, true, crafted.Contains);
            var names = plan.ToCraft.Select(x => x.Item).ToList();
            var ok = plan.ToCraft.Count(x => !x.Final) == crafted.Count && !names.Contains("Ginseng Lumber") && plan.ToCraft.Any(x => x.Final);
            if (!ok) bad++;
            Console.WriteLine($"{(ok ? "OK " : "BAD")} Artisan + prerequisites, Big Brush: every intermediate {all.ToCraft.Count()} recipes " +
                              $"({string.Join(", ", all.ToCraft.Select(x => x.Item))}); following the plan {plan.ToCraft.Count()} ({string.Join(", ", names)})");
        }
        // Today's buy list: 6 crafted leves sharing one pool of what you hold, each turned in 3 times (like a batch).
        var batch = flips.Where(r => r.Qty > 0).Take(6).ToList();
        var taken = new Dictionary<uint, int>();
        var bsteps = new List<CraftStep>();
        foreach (var r in batch)
        {
            var l = data.ById[r.Id];
            coster.Craft(coster.TopRecipe(l.TurnInItem, l.ClassJobId)!, l.TurnInQty * 3, taken, bsteps);
        }
        var over = taken.Count(kv => kv.Value > held.GetValueOrDefault(kv.Key));
        var heldSteps = bsteps.Where(s => s.How == "held").GroupBy(s => s.Item).Count(g => g.Sum(s => s.Qty) > held.GetValueOrDefault(g.Key));
        if (over + heldSteps > 0) bad++;
        Console.WriteLine($"{(over + heldSteps == 0 ? "OK " : "BAD")} batch of {batch.Count} crafted leves x3: {bsteps.Count(s => s.How is "market" or "vendor")} buys, " +
                          $"{bsteps.Count(s => s.How == "craft" && s.Depth > 0)} intermediates, {bsteps.Where(s => s.How == "held").Sum(s => s.Qty)} held items used; " +
                          $"items taken beyond what's held: {over + heldSteps}");
        return bad == 0 ? 0 : 1;
    }

    private static string Fmt(int? v) => v is { } x ? x.ToString("N0") : "-";
}
