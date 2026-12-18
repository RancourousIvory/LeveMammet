using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LeveMammet;
using Lumina;
using Lumina.Excel;

/// <summary>
/// Builds Teamcraft import links from the real plan (one crafter's leves, and a single leve while carrying
/// some of its item), then decodes each link the way Teamcraft's /import page does and checks every row.
/// </summary>
static class CraftCheck
{
    public static void Run(GameData gd, LeveData data, HashSet<uint> done, string planPath)
    {
        var recipes = new RecipeData(new Sheets(gd));
        Console.WriteLine($"\nRecipes: {recipes.ByItem.Count} craftable items");
        var trade = data.Leves.Where(l => l.Kind == LeveKind.Trade).ToList();
        Console.WriteLine($"Tradecraft leves with a turn-in item: {trade.Count(l => l.TurnInItem != 0)}/{trade.Count}, no recipe for: {trade.Count(l => l.TurnInItem != 0 && !recipes.ByItem.ContainsKey(l.TurnInItem))}");
        var plan = new PlanFile();
        plan.Refresh(planPath, DateTime.UtcNow, force: true);
        var mism = trade.Count(l => plan[l.Id] is { ItemId: not null } p && (p.ItemId != l.TurnInItem || p.Qty != l.TurnInQty));
        Console.WriteLine($"Turn-in item/qty differences vs plan.json: {mism}");
        var otherCrafter = trade.Count(l => recipes.Pick(l.TurnInItem, l.ClassJobId) is { } r && r.ClassJobId != l.ClassJobId);
        Console.WriteLine($"Turn-in items whose recipe isn't the leve's own crafter: {otherCrafter}");

        Func<uint, int> lvl = c => c == LeveData.CUL ? 100 : 60;
        var cul = trade.Where(l => l.ClassJobId == LeveData.CUL && !l.Large && !done.Contains(l.Id)).Select(l => (l, 1));
        var cp = CraftPlanner.Build(recipes, CraftPlanner.NeedsFor(cul, plan, true, false), lvl, (_, _) => 0);
        Console.WriteLine($"-- Culinarian, every leve: {cp.Lines.Count} items, {cp.Items} to make, HQ {cp.Lines.Count(l => l.Hq)}");
        Check(cp, recipes, data);

        // Capped at 35 allowances, with two Culinarian leves already in the journal (they come on top).
        var culLeves = cul.Select(x => x.l).ToList();
        var journal = culLeves.Where(l => l.Level >= 50).Take(2).Select(l => l.Id).ToList();
        var capped = CraftPlanner.PickLeves(culLeves, journal, 35, plan);
        Console.WriteLine($"-- Culinarian capped at 35: {capped.Count} leves ({capped.Count(x => journal.Contains(x.Leve.Id))} journal), " +
                          $"new Lv {capped.Where(x => !journal.Contains(x.Leve.Id)).Min(x => x.Leve.Level)}–{capped.Where(x => !journal.Contains(x.Leve.Id)).Max(x => x.Leve.Level)}");
        foreach (var g in capped.Skip(2).GroupBy(x => x.Leve.Levemete).Take(4))
            Console.WriteLine($"   {g.Key}: {string.Join(", ", g.Select(x => $"Lv{x.Leve.Level} {x.Leve.Name}"))}");
        var cappedPlan = CraftPlanner.Build(recipes, CraftPlanner.NeedsFor(capped, plan, true, false), lvl, (_, _) => 0);
        Console.WriteLine($"   list: {cappedPlan.Lines.Count} items, {cappedPlan.Items} to make (vs {cp.Items} for every leve)");
        if (CraftPlanner.PickLeves(culLeves, [], -1, plan).Count != culLeves.Count) Console.WriteLine("   BAD: uncapped drops leves");
        if (CraftPlanner.PickLeves(culLeves, [], 0, plan).Count != 0) Console.WriteLine("   BAD: cap 0 picks leves");

        // One leve, carrying some of its item: Not-so-secret Ingredient (HQ Royal Maple Syrup ×3, 3 turn-ins in the plan).
        var one = trade.First(l => l.Name == "Not-so-secret Ingredient");
        var single = CraftPlanner.Build(recipes, CraftPlanner.NeedsFor([(one, 1)], plan, true, false), lvl,
            (id, hq) => id == one.TurnInItem ? (hq ? 2 : 5) : 0);
        foreach (var l in single.Lines)
            Console.WriteLine($"-- single: {l.Item} need {l.Needed} have {l.Have} (HQ only) -> {l.ToMake} to make, HQ {l.Hq}");
        Check(single, recipes, data);

        // Artisan: same Culinarian leves, with and without intermediates; JSON written for the Artisan parse check.
        var outDir = Environment.GetEnvironmentVariable("LEVE_ARTISAN_OUT");
        foreach (var inter in new[] { false, true })
        {
            var ap = ArtisanPlan.Build(recipes, CraftPlanner.NeedsFor(cul, plan, true, false), lvl, (_, _) => 0, inter);
            Console.WriteLine($"-- Artisan, Culinarian, intermediates {inter}: {ap.ToCraft.Count()} recipes, {ap.Crafts} crafts, {ap.Raw.Count} raw, final first at index {ap.Lines.FindIndex(l => l.Final)}");
            foreach (var l in ap.Lines.Take(2))
                Console.WriteLine($"   d{l.Depth} {l.Item} x{l.Crafts} crafts (need {l.Needed}, yield {l.Recipe.Yield}){(l.Hq ? " HQ" : "")}");
            if (outDir != null)
                System.IO.File.WriteAllText(System.IO.Path.Combine(outDir, $"artisan-{inter}.json"), ap.ToJson("Leve Mammet: Culinarian", false));
        }
        // Today's buttons: a mixed batch (6 unfinished leves, 6 crafters, like the material order gives), both modes.
        // Pass: every turn-in item listed, and with prerequisites every crafted ingredient comes before what uses it.
        var mixed = trade.Where(l => !l.Large && !done.Contains(l.Id) && recipes.ByItem.ContainsKey(l.TurnInItem))
            .GroupBy(l => l.ClassJobId).Take(6).Select(g => (g.OrderByDescending(l => l.Level).First(), 1)).ToList();
        foreach (var inter in new[] { false, true })
        {
            var ap = ArtisanPlan.Build(recipes, CraftPlanner.NeedsFor(mixed, plan, true, false), _ => 100, (_, _) => 0, inter);
            var pos = ap.Lines.Select((l, i) => (l, i)).ToDictionary(x => x.l.Recipe.ItemId, x => x.i);
            var missing = mixed.Count(m => !ap.Lines.Any(l => l.Final && l.Recipe.ItemId == m.Item1.TurnInItem));
            var late = ap.Lines.SelectMany((l, i) => l.Recipe.Ingredients.Where(g => pos.TryGetValue(g.Item1, out var j) && j > i)).Count();
            var json = ap.ToJson("Leve Mammet: today + prerequisites", false);
            Console.WriteLine($"{(missing == 0 && late == 0 && (!inter || ap.Lines.Count(l => !l.Final) > 0) ? "OK " : "BAD")} Artisan today (mixed, prerequisites {inter}): " +
                              $"{mixed.Count} leves, {ap.ToCraft.Count()} recipes ({ap.Lines.Count(l => !l.Final)} prerequisites), {ap.Crafts} crafts, " +
                              $"turn-ins missing {missing}, ingredients after their user {late}, {json.Length} chars");
            if (outDir != null)
                System.IO.File.WriteAllText(System.IO.Path.Combine(outDir, $"artisan-today-{inter}.json"), json);
        }
        var apSingle = ArtisanPlan.Build(recipes, CraftPlanner.NeedsFor([(one, 1)], plan, true, false), lvl,
            (id, hq) => id == one.TurnInItem ? (hq ? 2 : 5) : 0, true);
        foreach (var l in apSingle.Lines) Console.WriteLine($"-- Artisan single: d{l.Depth} {l.Item} need {l.Needed} have {l.Have} -> {l.Crafts} crafts");
    }

    /// <summary>Mirrors Teamcraft's import.component.ts: atob → split ';' → split ',' → id, recipeId|null, +quantity.</summary>
    static void Check(CraftPlan cp, RecipeData recipes, LeveData data)
    {
        var link = cp.ToTeamcraftLink();
        if (!link.StartsWith(CraftPlan.TeamcraftAppImport) || cp.ToTeamcraftLink(app: false) != CraftPlan.TeamcraftWebImport + cp.TeamcraftCode())
            Console.WriteLine("   BAD link prefix");
        // The app routes teamcraft:///import/<code> as path segments; its import page then does atob(decodeURIComponent(code)).
        var encoded = link[CraftPlan.TeamcraftAppImport.Length..];
        if (encoded.Contains('/')) Console.WriteLine("   BAD: code would split the route");
        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(Uri.UnescapeDataString(encoded)));
        int ok = 0, bad = 0;
        foreach (var row in decoded.Split(';'))
        {
            var f = row.Split(',');
            var item = uint.Parse(f[0]);
            var recipeOk = f[1] != "null" && recipes.ByItem[item].Any(r => r.Id.ToString() == f[1]);
            if (f.Length == 3 && recipeOk && int.Parse(f[2]) > 0) ok++;
            else { bad++; Console.WriteLine($"   BAD row: {row}"); }
        }
        Console.WriteLine($"   link {link.Length} chars, {ok} rows ok, {bad} bad; first rows: {string.Join(" ; ", decoded.Split(';').Take(3).Select(r => { var f = r.Split(','); return $"{recipes.Name(uint.Parse(f[0]))} recipe {f[1]} x{f[2]}"; }))}");
        Console.WriteLine($"   {link[..Math.Min(90, link.Length)]}…");
    }

    sealed class Sheets(GameData gd) : ISheets
    {
        public ExcelSheet<T> Sheet<T>() where T : struct, IExcelRow<T> => gd.GetExcelSheet<T>()!;
        public SubrowExcelSheet<T> Subrows<T>() where T : struct, IExcelSubrow<T> => gd.GetSubrowExcelSheet<T>()!;
    }
}
