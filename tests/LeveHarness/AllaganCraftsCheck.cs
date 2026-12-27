using System;
using System.Collections.Generic;
using System.Linq;
using LeveMammet;

/// <summary>
/// Sends a mixed day's turn-ins to a stand-in for Allagan Tools' craft lists, which behaves as its 1.15.1.1 source does:
/// repeated names get a number, and item ids it doesn't know are dropped without an error.
/// </summary>
static class AllaganCraftsCheck
{
    private sealed class Fake : IAllaganCraftLists
    {
        public bool Up = true, Loaded = true;
        public HashSet<uint> Unknown = new();
        public readonly Dictionary<string, (string Name, Dictionary<uint, uint> Items)> All = new();
        public bool Ready() => Loaded ? Up : throw new InvalidOperationException("not registered");
        public Dictionary<string, string> Lists() => All.ToDictionary(kv => kv.Key, kv => kv.Value.Name);
        public Dictionary<uint, uint> Items(string key) => new(All[key].Items);
        public string Add(string name, Dictionary<uint, uint> items)
        {
            var (fixedName, n) = (name, 1);
            while (All.Values.Any(l => l.Name == fixedName))
                fixedName = $"{name} {++n}";
            var key = Guid.NewGuid().ToString("N");
            All[key] = (fixedName, items.Where(i => !Unknown.Contains(i.Key)).ToDictionary());
            return key;
        }
    }

    public static int Run(LeveData data, RecipeData recipes, string planPath)
    {
        var plan = new PlanFile();
        plan.Refresh(planPath, DateTime.UtcNow, force: true);
        var leves = data.Leves.Where(l => l.Kind == LeveKind.Trade && !l.Large && recipes.ByItem.ContainsKey(l.TurnInItem))
            .GroupBy(l => l.ClassJobId).Take(6).Select(g => (g.OrderByDescending(l => l.Level).First(), 1)).ToList();
        var needs = CraftPlanner.NeedsFor(leves, plan, true, false);
        CraftPlan Build(Func<uint, bool, int> have) => CraftPlanner.Build(recipes, needs, _ => 100, have);
        var full = Build((_, _) => 0);
        var first = full.Lines[0];

        var bad = 0;
        void Check(string what, bool ok, string message = "")
        {
            if (!ok) bad++;
            Console.WriteLine($"{(ok ? "OK " : "BAD")} {what}{(message.Length > 0 ? $": {message}" : "")}");
        }

        const string name = "Leve Mammet: today Dec 2";
        var at = new Fake();
        at.Add("Leve Mammet: today Dec 27", AllaganCrafts.Items(full)); // another day's: starts with the same letters
        var r = AllaganCrafts.Send(at, full, name);
        var want = needs.GroupBy(n => n.ItemId).ToDictionary(g => g.Key, g => (uint)g.Sum(n => n.Count));
        var sent = at.All.Values.Single(l => l.Name == name).Items;
        Check("every turn-in item, in items not crafts", r.Ok && sent.Count == want.Count && want.All(w => sent[w.Key] == w.Value), r.Message);

        r = AllaganCrafts.Send(at, full, name);
        Check("second click makes no copy", r.Ok && at.All.Count == 2, r.Message);

        var some = Build((id, hq) => id == first.Recipe.ItemId && hq ? 1 : 0);
        r = AllaganCrafts.Send(at, some, name);
        Check("one held: a new list with one fewer", r.Ok && at.All.Count == 3 && at.All.Values.Last().Name == name + " 2"
            && at.All.Values.Last().Items.GetValueOrDefault(first.Recipe.ItemId) == first.Needed - 1, r.Message);
        r = AllaganCrafts.Send(at, some, name);
        Check("the numbered list is recognised too", r.Ok && at.All.Count == 3, r.Message);

        // Crafting one counts Allagan Tools' amount down, and a finished item can stay with 0 left.
        var key = at.All.First(kv => kv.Value.Name == name).Key;
        at.All.Remove(at.All.Last().Key);
        at.All[key].Items[first.Recipe.ItemId]--;
        at.All[key].Items[1] = 0;
        r = AllaganCrafts.Send(at, some, name);
        Check("crafted one since: same list", r.Ok && at.All.Count == 2, r.Message);

        var none = new Fake();
        r = AllaganCrafts.Send(none, Build((_, _) => 999), name);
        Check("nothing to craft: no list", r.Ok && none.All.Count == 0, r.Message);
        r = AllaganCrafts.Send(new Fake { Unknown = [first.Recipe.ItemId] }, full, name);
        Check("a dropped item is reported", !r.Ok, r.Message);
        r = AllaganCrafts.Send(new Fake { Up = false }, full, name);
        Check("still starting", !r.Ok, r.Message);
        r = AllaganCrafts.Send(new Fake { Loaded = false }, full, name);
        Check("not installed", !r.Ok, r.Message);
        return bad == 0 ? 0 : 1;
    }
}
