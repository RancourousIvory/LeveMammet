using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using LeveMammet;
using Lumina;
using Lumina.Excel.Sheets;

/// <summary>
/// Repeat turn-ins, both ways of doing them (--repeats, and with your own bag as part of --turnin): what each leve allows
/// and pays is read from the raw CraftLeve and Leve sheets, not from the plugin's tables.
/// </summary>
static class RepeatCheck
{
    static int bad;

    static void Expect(bool ok, string what)
    {
        Console.WriteLine($"{(ok ? "OK " : "BAD")} {what}");
        if (!ok) bad++;
    }

    /// <param name="bag">Your own bag, or null for a made-up one holding a few of every item.</param>
    public static int Run(GameData gd, LeveData data, ISheets sheets, string fixtures, IReadOnlySet<uint> done, Func<uint, bool, int>? bag = null)
    {
        bad = 0;
        var leves = gd.GetExcelSheet<Leve>()!;
        var craft = gd.GetExcelSheet<CraftLeve>()!;
        int Allowed(LeveInfo l) => craft.GetRow(leves.GetRow(l.Id).DataId.RowId).Repeats + 1;
        var recipes = new RecipeData(sheets);
        var trade = data.Leves.Where(l => l.Kind == LeveKind.Trade && l.TurnInItem != 0).ToList();
        Console.WriteLine($"Turn-ins a tradecraft leve allows: {string.Join(", ", trade.GroupBy(Allowed).OrderBy(g => g.Key).Select(g => $"{g.Key} on {g.Count()}"))}");
        bag ??= (id, hq) => id % 4 != 0 ? 0 : (int)(id / 4 % (hq ? 5u : 7u));

        var store = MarketStore.Load(fixtures);
        foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, MarketItem>>(File.ReadAllText(Path.Combine(fixtures, "ingredients.json")))!)
            store.Dc.TryAdd(k, v);
        var vendors = new VendorIndex(sheets).Prices();
        var coster = new CraftCoster(recipes, store, vendors, _ => 100, new Dictionary<uint, int>());
        PlanDoc Score(Func<LeveInfo, int?>? turnIns, CraftCoster? c) =>
            Scorer.Score(data, store, vendors, null, "Primal", "Siren", DateTimeOffset.UnixEpoch, c, turnIns);
        var byGil = Score(null, coster);

        foreach (var mode in new[] { RepeatMode.MaxXp, RepeatMode.AchievementOnly })
            foreach (var level in new[] { 99, 100 })
            {
                Console.WriteLine($"\n-- {mode}, every class {level}");
                var credit = mode == RepeatMode.AchievementOnly;
                int? Fix(LeveInfo l) => RepeatRule.Fixed(mode, l, level, 100);
                var doc = Score(Fix, coster);
                var plan = new PlanFile();
                plan.Set(doc);
                var rule = new RepeatRule(mode, plan, _ => level, 100);
                var snap = new PlayerSnapshot { IsDone = done.Contains, ClassLevel = _ => level, CombatLevel = 100, GrandCompany = 1, ItemCount = bag };

                int Want(LeveInfo l) => credit ? 1 : level < 100 ? Allowed(l) : 1 + byGil.Rows.First(r => r.Id == l.Id).ExtraTurnIns;
                var want = trade.ToDictionary(l => l.Id, Want);
                Expect(trade.All(l => rule.Wanted(l) == want[l.Id] && plan[l.Id]!.ItemsNeeded == want[l.Id] * l.TurnInQty), "every leve is planned for the right number of turn-ins, items too");
                Expect(doc.Spam.SequenceEqual(byGil.Spam) && doc.Spam.All(id => Same(plan.ForGil(id)!, byGil.Rows.First(r => r.Id == id))), "the gil list still goes by gil");
                foreach (var d in new[] { doc, Score(Fix, null) })
                {
                    // Gross is what the sheet pays for that many turn-ins; net is gross less the items.
                    var off = d.Rows.Where(r => want.ContainsKey(r.Id) && r.UnitCost != null && Fix(data.ById[r.Id]) != null
                        && (r.Gross != leves.GetRow(r.Id).GilReward * (r.Hq ? 2 : 1) * want[r.Id] || Math.Abs(r.Gross!.Value - (double)r.UnitCost!.Value * r.ItemsNeeded - r.Net!.Value) > r.ItemsNeeded + 2)).ToList();
                    Expect(off.Count == 0, $"gil adds up{(ReferenceEquals(d, doc) ? "" : " (buying only)")}: {off.Count} wrong");
                }

                var ready = TurnIns.Ready(data, snap, [], new HashSet<uint>(), rule);
                Expect(ready.All(t => t.Times <= (credit ? 1 : Allowed(t.Leve)) && t.Missing == Math.Max(0, want[t.Leve.Id] - t.Times)), $"{ready.Count} leves ready, {ready.Count(t => t.Missing > 0)} with turn-ins missing");
                Expect(ready.All(t => t.Xp == (level == 100 ? 0 : (long)leves.GetRow(t.Leve.Id).ExpReward * (2 * t.HqTimes + t.NqTimes))), $"XP matches the Leve sheet: {ready.Sum(t => t.Xp):N0}");
                Expect(ready.GroupBy(t => t.Leve.TurnInItem).All(g => g.Sum(t => t.HqTimes * t.Leve.TurnInQty) <= bag(g.Key, true) && g.Sum(t => t.NqTimes * t.Leve.TurnInQty) <= bag(g.Key, false)), "no item is used twice");
                if (credit)
                    Expect(ready.Where(t => t.HqTimes > 0).All(t => bag(t.Leve.TurnInItem, false) - ready.Where(o => o.Leve.TurnInItem == t.Leve.TurnInItem).Sum(o => o.NqTimes * o.Leve.TurnInQty) < t.Leve.TurnInQty), "HQ is only handed in where there isn't enough NQ");

                // Make exactly what the list says, and every leve on it can be handed in in full.
                var picked = CraftPlanner.PickLeves(trade.Where(snap.CanTake), [], -1, plan, null, ready);
                var needs = CraftPlanner.NeedsFor(picked, plan, true, false, ready.ToDictionary(t => t.Leve.Id), rule);
                var made = CraftPlanner.Build(recipes, needs, _ => 100, bag).ToMake.ToDictionary(x => x.Recipe.ItemId);
                var artisan = ArtisanPlan.Build(recipes, needs, _ => 100, bag, false);
                Expect(artisan.Lines.Where(x => x.Final && x.Crafts > 0).All(x => made.TryGetValue(x.Recipe.ItemId, out var m) && x.Crafts == (m.ToMake + x.Recipe.Yield - 1) / x.Recipe.Yield)
                       && artisan.ToCraft.Count() == made.Count, $"Artisan makes the same {made.Count} items");
                var ids = picked.Select(x => x.Leve.Id).ToHashSet();
                var mixed = picked.Select(x => x.Leve).Where(l => !plan[l.Id]!.Hq).Select(l => l.TurnInItem).ToHashSet(); // NQ lists count both qualities
                var after = TurnIns.Ready(data, new PlayerSnapshot { IsDone = id => !ids.Contains(id), ClassLevel = _ => level, CombatLevel = 100,
                    ItemCount = (id, hq) => bag(id, hq) + (made.TryGetValue(id, out var m) && m.Hq == hq ? m.ToMake : 0) }, [], new HashSet<uint>(), rule).ToDictionary(t => t.Leve.Id);
                var unfinished = picked.Where(x => !mixed.Contains(x.Leve.TurnInItem) && !(after.TryGetValue(x.Leve.Id, out var t) && t.Missing == 0)).ToList();
                Expect(unfinished.Count == 0, $"after crafting the list, all {picked.Count(x => !mixed.Contains(x.Leve.TurnInItem))} HQ leves can be handed in in full ({unfinished.Count} can't{string.Concat(unfinished.Take(3).Select(x => ", " + x.Leve.Name))})");

                var phase = Phases.Compute(data, snap)[2];
                var started = ready.Where(t => t.Missing > 0).Take(8).Select(t => t.Leve.Id).ToList(); // in the journal, so they're listed (and first in line for shared items)
                var today = Batcher.Build(data, plan, snap, phase, 40, started, 14, new HashSet<uint>(), null, rule);
                var buy = today.Shopping.Sum(s => s.Short);
                var rows = today.Rows.ToList();
                Expect(rows.Where(r => r.Ready != null).Sum(r => r.Ready!.More) <= buy && started.All(id => rows.Any(r => r.Leve.Id == id && r.Ready != null)),
                    $"today's buy list covers the {rows.Sum(r => r.Ready?.More ?? 0)} items missing from {started.Count} started leves ({buy} in all)");
                Expect(rows.Where(r => r.Ready == null).All(r => r.Need == want[r.Leve.Id] * r.Leve.TurnInQty), "today's other leves ask for the right amount");
            }

        Console.WriteLine($"\n{(bad == 0 ? "All repeat checks pass" : $"{bad} repeat checks FAILED")}");
        return bad == 0 ? 0 : 1;
    }

    static bool Same(PlanRow a, PlanRow b) => JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b);
}
