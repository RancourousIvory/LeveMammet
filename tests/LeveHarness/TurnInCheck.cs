using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using LeveMammet;
using Lumina;
using Lumina.Excel.Sheets;

/// <summary>
/// "What can I hand in now?" on a saved bag (--turnin file; not kept in git). Made for the case Today got wrong on 2026-12-20: a big
/// crafting list was finished, its turn-ins sat in the bags, and none of them were in today's leves. Every planned row is
/// checked against the raw CraftLeve sheet and the saved bag, not against the plugin's own tables.
/// </summary>
static class TurnInCheck
{
    static int bad;

    static void Expect(bool ok, string what)
    {
        Console.WriteLine($"{(ok ? "OK " : "BAD")} {what}");
        if (!ok) bad++;
    }

    public static int Run(GameData gd, LeveData data, ISheets sheets, string planPath, string bagFile, string doneFile)
    {
        // "undone" leves are taken off the made-up done set. Or "done" is the whole set.
        using var doc = JsonDocument.Parse(File.ReadAllText(bagFile));
        var items = doc.RootElement.GetProperty("items").EnumerateArray()
            .Select(e => (Id: e.GetProperty("id").GetUInt32(), Hq: e.GetProperty("hq").GetBoolean(),
                Qty: e.GetProperty("qty").GetInt32(), Place: e.GetProperty("place").GetString()!)).ToList();
        HashSet<uint> done;
        if (doc.RootElement.TryGetProperty("done", out var d))
            done = d.EnumerateArray().Select(e => e.GetUInt32()).ToHashSet();
        else
        {
            using var made = JsonDocument.Parse(File.ReadAllText(doneFile));
            done = made.RootElement.GetProperty("characters").EnumerateObject().First().Value.GetProperty("done")
                .EnumerateArray().Select(e => e.GetUInt32()).ToHashSet();
            foreach (var u in doc.RootElement.GetProperty("undone").EnumerateArray())
                done.Remove(u.GetUInt32());
        }
        int Bag(uint id, bool hq) => items.Where(i => i.Id == id && i.Hq == hq && i.Place == "bags").Sum(i => i.Qty);
        string Elsewhere(uint id) => items.Any(i => i.Id == id && i.Place == "armoury") ? "Armoury Chest"
            : items.Any(i => i.Id == id && i.Place == "saddlebag") ? "saddlebag" : "";
        PlayerSnapshot Snap(int level, Func<uint, bool, int> count) => new()
            { IsDone = done.Contains, ClassLevel = _ => level, CombatLevel = 100, GrandCompany = 1, ItemCount = count };

        var none = new HashSet<uint>();
        var plan = new PlanFile();
        plan.Refresh(planPath, DateTime.UtcNow, force: true);
        var recipes = new RecipeData(sheets);
        var trade = data.Leves.Where(l => l.Kind == LeveKind.Trade && l.TurnInItem != 0).ToList();
        var idx = MaterialIndex.Build(recipes, trade, l => !done.Contains(l.Id), l => 1 + (plan[l.Id]?.ExtraTurnIns ?? 0), _ => 100);
        var held = items.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.Sum(i => i.Qty));
        var order = MaterialOrder.Flatten(MaterialOrder.Build(idx, trade.Where(l => !l.Large && !done.Contains(l.Id)),
            i => held.GetValueOrDefault(i), l => plan[l.Id]?.NetPerAllowance, RetireRule.HeldLowestLevel));

        // The failing case: the order alone, which is all Today used to follow.
        var all100 = Snap(100, Bag);
        var readyIds = TurnIns.Ready(data, all100, [], none).Select(t => t.Leve.Id).ToHashSet();
        var first = order.Where(all100.CanTake).Take(6).ToList();
        Console.WriteLine($"The material order's first 6 leves: {string.Join(", ", first.Select(l => l.Name))}");
        Expect(first.Count(l => readyIds.Contains(l.Id)) == 0, $"this bag reproduces the bug: {first.Count(l => readyIds.Contains(l.Id))} of them are ready, of {readyIds.Count} ready leves");

        // One level under the cap, so XP ranks; then at the cap, where gil does.
        foreach (var level in new[] { 99, 100 })
        {
            var snap = Snap(level, Bag);
            var ready = TurnIns.Ready(data, snap, [], none);
            Console.WriteLine($"\n-- every class {level}: {ready.Count} leves ready");
            Expect(ready.Count > 6, "the bag holds more ready leves than one session");
            CheckAgainstSheets(gd, ready, Bag);
            var missed = trade.Where(l => snap.CanTake(l) && ready.All(t => t.Leve.Id != l.Id)
                                          && (Bag(l.TurnInItem, true) >= l.TurnInQty || Bag(l.TurnInItem, false) >= l.TurnInQty)
                                          && ready.All(t => t.Leve.TurnInItem != l.TurnInItem)).ToList();
            Expect(missed.Count == 0, $"no leve with its items in the bag is missed ({missed.Count})");
            double Key(TurnIn t) => level == 100 ? t.GilPerAllowance : t.XpPerAllowance;
            Expect(ready.Zip(ready.Skip(1)).All(x => Key(x.First) >= Key(x.Second)), $"ranked by {(level == 100 ? "gil" : "XP")} per allowance");

            foreach (var phase in Phases.Compute(data, snap))
            {
                var b = Batcher.Build(data, plan, snap, phase, 40, [], 6, none, order);
                var size = phase.Number == 5 ? 10 : 6; // phase 5 always plans for an (L) leve's 10 allowances
                Expect(b.Rows.Count(r => r.Ready != null) == size && b.Rows.Count() == size && b.Rows.All(r => !r.Short),
                    $"phase {phase.Number}: Today lists {b.Rows.Count(r => r.Ready != null)} ready leves of {b.Rows.Count()}");
                Expect(b.Shopping.Count == 0 && b.MoreReady == ready.Count - size, "  nothing to buy for them, and the rest are counted");
            }

            var two = Batcher.Build(data, plan, Snap(level, (i, q) => i == ready[0].Leve.TurnInItem || i == ready[1].Leve.TurnInItem ? Bag(i, q) : 0),
                Phases.Compute(data, snap)[2], 40, [], 6, none, order);
            Expect(two.Rows.Count() == 6 && two.Rows.Count(r => r.Ready != null) is >= 2 and < 6, "with a few ready, the phase's own leves fill the rest");

            var all = TurnIns.Fit(ready, 100);
            Expect(all.Count == ready.Count || all.Sum(t => t.Leve.Cost) > 100 - ready.Max(t => t.Leve.Cost), $"100 allowances: the bag plan has {all.Count} of {ready.Count} ready leves");
            Expect(all.Count > Batcher.JournalMax, "  more than the journal's 16 slots");
            Expect(TurnIns.Fit(ready, 20).Sum(t => t.Leve.Cost) == 20, "20 allowances: the plan uses all 20");
            var fit = TurnIns.Fit(ready, 14);
            var bagPlan = Batcher.FromBag(plan, ready, fit);
            Expect(bagPlan.NewAllowances <= 14 && bagPlan.Rows.Count() == fit.Count, $"14 allowances: bag plan has {fit.Count} leves for {bagPlan.NewAllowances}");
            Expect(bagPlan.Groups.Select(g => (g.Anchor.Levemete, g.Anchor.Map)).Distinct().Count() == bagPlan.Groups.Count, "each levemete listed once");
            foreach (var g in bagPlan.Groups)
            {
                Console.WriteLine($"   [{g.Label}]");
                foreach (var t in g.Rows.Select(r => r.Ready!))
                    Console.WriteLine($"     {LeveData.Abbr(t.Leve.ClassJobId)} Lv{t.Leve.Level,3} {t.Leve.Name,-38} {t.Quality} {t.Leve.TurnInName} ({t.Times}/{t.MaxTimes})  {t.Xp:N0} XP  {t.Gil:N0} gil");
            }

            var out_ = TurnIns.NotPlanned(data, snap, ready, ready, none, Elsewhere);
            Expect(out_.All(x => ready.All(t => t.Leve.TurnInItem != x.ItemId)), $"left out, with a reason: {out_.Count}");
            if (level == 99)
                foreach (var x in out_)
                    Console.WriteLine($"     {x.Item}: {x.Why}");

            // The crafting list for every crafter: covered leves come first and need nothing made.
            var picked = CraftPlanner.PickLeves(trade.Where(l => !l.Large && snap.CanTake(l)), [], 14, plan, order, ready);
            var covered = ready.Where(t => t.Times >= 1 + (plan[t.Leve.Id]?.ExtraTurnIns ?? 0)).ToDictionary(t => t.Leve.Id);
            var list = CraftPlanner.Build(recipes, CraftPlanner.NeedsFor(picked, plan, true, false, covered), _ => 100, Bag);
            Expect(picked.All(x => ready.Any(t => t.Leve.Id == x.Leve.Id)), "crafting list: your next allowances go to ready leves first");
            Expect(list.ToMake.All(l => picked.Any(x => x.Leve.TurnInItem == l.Recipe.ItemId && !covered.ContainsKey(x.Leve.Id))), "  nothing is made for covered leves");
        }

        // Made-up bags for the rules the snapshot doesn't reach.
        Console.WriteLine("\n-- rules");
        var triple = trade.First(l => l.Name == "Let Loose the Juice"); // 3 items a turn-in, 3 turn-ins
        TurnIn? With(int hq, int nq) => TurnIns.Check(triple, Snap(99, Bag), new BagStock((i, q) => i == triple.TurnInItem ? q ? hq : nq : 0), false);
        Expect(With(2, 2) == null, "2 HQ + 2 NQ isn't one turn-in of 3");
        Expect(With(0, 3) is { NqTimes: 1, HqTimes: 0 }, "NQ counts even where the gil plan wants HQ");
        Expect(With(6, 9) is { HqTimes: 2, NqTimes: 1 }, "HQ first, NQ for the turn-ins left");
        Expect(With(30, 30) is { HqTimes: 3, NqTimes: 0 }, "never more than the leve's turn-ins");
        Expect(With(3, 0)!.Xp == 2 * With(0, 3)!.Xp, "HQ pays double");
        var shared = trade.Where(l => !l.Large && !l.Name.Contains("(L)")).GroupBy(l => l.TurnInItem).First(g => g.Count() > 1 && g.All(l => l.TurnInQty == 1 && l.Repeats == 0)).ToList();
        var one = new PlayerSnapshot { IsDone = _ => false, ClassLevel = _ => 99, ItemCount = (i, q) => i == shared[0].TurnInItem && q ? 1 : 0 };
        Expect(TurnIns.Ready(data, one, [], none).Count == 1, $"one {shared[0].TurnInName} isn't promised to both {shared[0].Name} and {shared[1].Name}");
        Expect(TurnIns.Ready(data, one, [], shared.Select(l => l.Id).ToHashSet()).Count == 0, "skipped leves stay out");
        var last = TurnIns.Ready(data, Snap(99, Bag), [], none)[^1].Leve.Id;
        var j = TurnIns.Ready(data, Snap(99, Bag), [last], none);
        Expect(j[0].Leve.Id == last && j[0].InJournal, "a ready journal leve comes first");
        Expect(TurnIns.Fit(j, 0, 0).Count == 1, "without allowances only journal leves are planned");

        // Retainers and the saddlebag count for the bag plan, fetched first; today's leves still use the bags alone.
        Console.WriteLine("\n-- with retainers and the saddlebag");
        var away = new AwayStock(items.Where(i => i.Place is "retainer" or "saddlebag")
            .Select(i => new AwayStack(i.Id, i.Hq, i.Qty, i.Place == "saddlebag" ? "saddlebag" : "retainer")).ToList());
        int All(uint id, bool hq) => Bag(id, hq) + away.Count(id, hq);
        var bagOnly = TurnIns.Ready(data, Snap(99, Bag), [], none);
        var withAway = TurnIns.Ready(data, Snap(99, All), [], none);
        Expect(withAway.Count > bagOnly.Count, $"{withAway.Count} leves ready counting retainers, {bagOnly.Count} from the bags alone");
        CheckAgainstSheets(gd, withAway, All);
        var (fetched, fetch) = TurnIns.Fetches(TurnIns.Fit(withAway, 100), Bag, away);
        Expect(fetch.GroupBy(f => (f.Where, f.Item, f.Hq)).All(g => g.Sum(f => f.Qty) <= away.Stacks.Where(s => s.Where == g.Key.Where && s.Item == g.Key.Item && s.Hq == g.Key.Hq).Sum(s => s.Qty)),
            $"{fetch.Sum(f => f.Qty)} items to fetch, none more than the retainers and saddlebag hold");
        foreach (var g in fetched.GroupBy(t => t.Leve.TurnInItem))
            foreach (var hq in new[] { true, false })
            {
                var used = g.Sum(t => (hq ? t.HqTimes : t.NqTimes) * t.Leve.TurnInQty);
                var got = fetch.Where(f => f.Item == g.Key && f.Hq == hq).Sum(f => f.Qty);
                if (used != Math.Min(used, Bag(g.Key, hq)) + got)
                    Expect(false, $"  {g.First().Leve.TurnInName} {(hq ? "HQ" : "NQ")}: hands in {used}, bags {Bag(g.Key, hq)} + fetched {got}");
            }
        Expect(fetched.Where(t => t.Fetch.Length == 0).All(t => bagOnly.Any(b => b.Leve.TurnInItem == t.Leve.TurnInItem)), "the bags are used before anything is fetched");
        Expect(fetched.Count(t => t.Fetch.Length > 0) > 0, $"{fetched.Count(t => t.Fetch.Length > 0)} leves need something fetched");
        foreach (var f in fetch.Take(5))
            Console.WriteLine($"     {f.Where}: {f.Qty}× {(f.Hq ? "HQ " : "")}{f.Name}");

        Console.WriteLine("\n== Repeat turn-ins on this bag");
        bad += RepeatCheck.Run(gd, data, sheets, Path.GetDirectoryName(doneFile)!, done, Bag);
        Console.WriteLine($"\n{(bad == 0 ? "All turn-in checks pass" : $"{bad} turn-in checks FAILED")}");
        return bad == 0 ? 0 : 1;
    }

    /// <summary>Hands every planned turn-in over from a copy of the bag, with item ids and amounts read straight from the game.</summary>
    static void CheckAgainstSheets(GameData gd, List<TurnIn> ready, Func<uint, bool, int> bag)
    {
        var leves = gd.GetExcelSheet<Leve>()!;
        var craft = gd.GetExcelSheet<CraftLeve>()!;
        var left = new Dictionary<(uint, bool), int>();
        int wrong = 0, short_ = 0, pay = 0;
        foreach (var t in ready)
        {
            var leve = leves.GetRow(t.Leve.Id);
            var cl = craft.GetRow(leve.DataId.RowId);
            if (t.Times > cl.Repeats + 1) wrong++;
            foreach (var hq in Enumerable.Repeat(true, t.HqTimes).Concat(Enumerable.Repeat(false, t.NqTimes)))
                for (var i = 0; i < cl.Item.Count; i++)
                {
                    var id = cl.Item[i].RowId;
                    if (id == 0 || cl.ItemCount[i] == 0) continue;
                    if (id != t.Leve.TurnInItem) wrong++;
                    var key = (id, hq);
                    left[key] = left.GetValueOrDefault(key, bag(id, hq)) - cl.ItemCount[i];
                    if (left[key] < 0) short_++;
                }
            if (t.Gil != leve.GilReward * (2 * t.HqTimes + t.NqTimes)) pay++;
        }
        Expect(wrong == 0 && short_ == 0 && pay == 0, $"raw CraftLeve sheet: wrong items {wrong}, items the bag doesn't have {short_}, wrong pay {pay}");
    }
}
