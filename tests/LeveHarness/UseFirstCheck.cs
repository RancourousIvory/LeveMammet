using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LeveMammet;

/// <summary>
/// The "use first" list (--usefirst, or --usefirst file with your own item names, one per line): the leves that need a
/// listed item go ahead of the other new leves in every phase and in the crafting lists, behind the journal and what's ready.
/// </summary>
static class UseFirstCheck
{
    static int bad;

    static void Expect(bool ok, string what)
    {
        Console.WriteLine($"{(ok ? "OK " : "BAD")} {what}");
        if (!ok) bad++;
    }

    const string Sample = "- Cotton Boll\r\n12x iron ore\n\nElm Log, Tin Ore\nCotton Boll\nFire Shard\nNot An Item\n";

    public static int Run(LeveData data, ISheets sheets, string scored, IReadOnlySet<uint> done, string? file)
    {
        bad = 0;
        var recipes = new RecipeData(sheets);
        var plan = new PlanFile();
        plan.Refresh(scored, DateTime.UtcNow, force: true);
        var trade = data.Leves.Where(l => l.Kind == LeveKind.Trade && l.TurnInItem != 0).ToList();
        var idx = MaterialIndex.Build(recipes, trade, l => !done.Contains(l.Id), l => 1 + (plan[l.Id]?.ExtraTurnIns ?? 0), _ => 100);
        var known = idx.Users.Keys.Concat(idx.DoneUsers.Keys).Distinct().ToDictionary(i => i, recipes.Name);

        var (sample, unknown) = UseFirst.Parse(Sample, known);
        Expect(sample.Select(recipes.Name).SequenceEqual(["Cotton Boll", "Iron Ore", "Elm Log", "Tin Ore"]) && unknown.SequenceEqual(["Fire Shard", "Not An Item"]),
            $"pasted names: found {string.Join(", ", sample.Select(recipes.Name))}; not found {string.Join(", ", unknown)}");
        var items = sample;
        if (file != null)
        {
            (items, unknown) = UseFirst.Parse(File.ReadAllText(file), known);
            Expect(unknown.Count == 0, $"{file}: {items.Count} items found, not found: {(unknown.Count == 0 ? "none" : string.Join(", ", unknown))}");
        }
        var first = items.ToHashSet();
        foreach (var i in items)
        {
            var users = (idx.Users.GetValueOrDefault(i) ?? new()).Where(u => !u.Leve.Large).ToList();
            Console.WriteLine($"     {recipes.Name(i)}: {users.Count} leves{(users.Count == 0 ? "" : $", Lv {users.Min(u => u.Leve.Level)}-{users.Max(u => u.Leve.Level)}")}");
        }

        var normal = trade.Where(l => !l.Large && !done.Contains(l.Id)).ToList();
        // Read off each leve's own recipe tree, not the item → leves table the order works from.
        var should = normal.Where(l => MaterialIndex.Expand(recipes, l, 1, _ => 100).Keys.Any(first.Contains)).Select(l => l.Id).ToHashSet();
        Func<uint, int> held = i => first.Contains(i) ? 100000 : (int)(i % 5);
        Func<LeveInfo, int?> npa = l => plan[l.Id]?.NetPerAllowance;
        var none = new HashSet<uint>();
        foreach (var rule in new[] { RetireRule.HeldFewestLeves, RetireRule.HeldLowestLevel })
        {
            Console.WriteLine($"\n-- {rule}");
            var before = MaterialOrder.Flatten(MaterialOrder.Build(idx, normal, held, npa, rule));
            var steps = MaterialOrder.Build(idx, normal, held, npa, rule, first);
            var all = MaterialOrder.Flatten(steps);
            var listed = MaterialOrder.Flatten(steps.Where(s => s.Listed));
            Expect(listed.Select(l => l.Id).ToHashSet().SetEquals(should), $"{listed.Count} leves use a listed item, every one of them found");
            Expect(all.Take(listed.Count).SequenceEqual(listed), "they are the front of the material order");
            Expect(all.Count == normal.Count && all.Distinct().Count() == normal.Count, "no leve is lost or repeated");
            Expect(steps[0].Leves.Count == idx.Users[steps[0].Material].Count(u => !u.Leve.Large), $"first step does all {steps[0].Leves.Count} leves for {recipes.Name(steps[0].Material)}");
            Expect(MaterialOrder.Flatten(MaterialOrder.Build(idx, normal, held, npa, rule, first, firstOnly: true)).SequenceEqual(listed), "the level order gets the same ones");
            Expect(MaterialOrder.Flatten(MaterialOrder.Build(idx, normal, held, npa, rule, none)).SequenceEqual(before), "an empty list changes nothing");

            // Stock: nothing held moves nothing, and a little only moves the leves it covers.
            List<LeveInfo> Front(Func<uint, int> stock, Func<LeveInfo, bool>? can = null) => MaterialOrder.Flatten(
                MaterialOrder.Build(idx, normal, i => first.Contains(i) ? stock(i) : held(i), npa, rule, first, false, can).Where(s => s.Listed));
            Expect(Front(_ => 0).Count == 0, "with none in stock no leve moves up");
            var gone = items.First(i => idx.Users.GetValueOrDefault(i)?.Any(u => !u.Leve.Large) == true);
            var rest = Front(i => i == gone ? 0 : 100000);
            Expect(rest.All(l => idx.ByLeve[l.Id].Keys.Any(i => i != gone && first.Contains(i))) && rest.Count == should.Count(id => idx.ByLeve[id].Keys.Any(i => i != gone && first.Contains(i))),
                $"with no {recipes.Name(gone)}, only leves for the other items move up ({rest.Count})");
            foreach (var n in new[] { 1, 7, 40 })
            {
                var some = Front(_ => n);
                var over = 0;
                var stock = items.ToDictionary(i => i, _ => n);
                foreach (var l in some)
                {
                    if (!idx.ByLeve[l.Id].Any(kv => stock.TryGetValue(kv.Key, out var s) && s >= kv.Value)) over++;
                    foreach (var (i, a) in idx.ByLeve[l.Id])
                        if (stock.ContainsKey(i)) stock[i] = Math.Max(0, stock[i] - a);
                }
                var missed = normal.Count(l => !some.Contains(l) && idx.ByLeve[l.Id].Any(kv => stock.TryGetValue(kv.Key, out var s) && s >= kv.Value));
                Expect(over == 0 && missed == 0, $"{n} of each: {some.Count} leves move up, {over} without stock for them, {missed} the rest would still cover");
            }
            Expect(Front(_ => 100000, l => l.Level <= 50).All(l => l.Level <= 50), "a leve you can't take yet doesn't use up stock");

            foreach (var level in new[] { 30, 100 })
            {
                PlayerSnapshot Snap(Func<uint, bool, int> bag) => new()
                    { IsDone = done.Contains, ClassLevel = _ => level, CombatLevel = 100, GrandCompany = 1, ItemCount = bag };
                var snap = Snap((_, _) => 0);
                var take = listed.Where(snap.CanTake).ToList();
                foreach (var phase in Phases.Compute(data, snap))
                {
                    var b = Batcher.Build(data, plan, snap, phase, 40, [], 6, none, all, null, listed);
                    var size = phase.Number == 5 ? 10 : 6;
                    var got = b.Rows.Select(r => r.Leve.Id).ToHashSet();
                    Expect(got.IsSupersetOf(take.Take(size).Select(l => l.Id)) && b.NewAllowances <= size && b.Rows.Count() == got.Count,
                        $"Lv {level}, phase {phase.Number}: today has the first {Math.Min(size, take.Count)} of {take.Count} you can take");
                }
                if (take.Count < 3)
                    continue;

                // One listed leve skipped, another leve in the journal, a third one ready.
                var other = normal.First(l => snap.CanTake(l) && !should.Contains(l.Id) && l.Cost == 1);
                var ready = normal.First(l => snap.CanTake(l) && !should.Contains(l.Id) && l.TurnInItem != other.TurnInItem && l.Cost == 1);
                var with = Snap((i, hq) => i == ready.TurnInItem && hq ? ready.TurnInQty : 0);
                var today = Batcher.Build(data, plan, with, Phases.Compute(data, with)[2], 40, [other.Id], 4, new HashSet<uint> { take[0].Id }, all, null, listed);
                var ids = today.Rows.Select(r => r.Leve.Id).ToHashSet();
                Expect(ids.SetEquals([other.Id, ready.Id, take[1].Id, take[2].Id]), "journal and ready leves keep their place, a skipped one stays out");
                foreach (var order in new[] { all, null })
                {
                    var picked = CraftPlanner.PickLeves(normal.Where(with.CanTake), [other.Id], take.Count + 2, plan, order, TurnIns.Ready(data, with, [other.Id], none), listed)
                        .Select(x => x.Leve).ToList();
                    Expect(picked[0] == other && picked[1] == ready && picked.Skip(2).Take(take.Count).SequenceEqual(take) && !should.Contains(picked[^1].Id),
                        $"crafting list, {(order == null ? "level" : "material")} order: journal, ready, the {take.Count} listed, then the rest");
                }
            }
        }
        Console.WriteLine($"\n{(bad == 0 ? "All use-first checks pass" : $"{bad} use-first checks FAILED")}");
        return bad == 0 ? 0 : 1;
    }
}
