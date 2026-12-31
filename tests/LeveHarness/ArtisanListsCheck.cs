using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using LeveMammet;

/// <summary>Sends a mixed day's crafts, prerequisites included, to a stand-in for Artisan's list calls.</summary>
static class ArtisanListsCheck
{
    private sealed class Fake : IArtisanLists
    {
        public bool Loaded = true, Refuses;
        public readonly Dictionary<int, JsonElement> All = new();
        public Dictionary<int, string> Lists() =>
            Loaded ? All.ToDictionary(kv => kv.Key, kv => kv.Value.GetProperty("Name").GetString()!) : throw new InvalidOperationException("not registered");
        public int Import(string json)
        {
            if (Refuses) return 0;
            All[100 + All.Count] = JsonDocument.Parse(json).RootElement;
            return 99 + All.Count;
        }
    }

    public static int Run(LeveData data, RecipeData recipes, string planPath)
    {
        var plan = new PlanFile();
        plan.Refresh(planPath, DateTime.UtcNow, force: true);
        var leves = data.Leves.Where(l => l.Kind == LeveKind.Trade && !l.Large && recipes.ByItem.ContainsKey(l.TurnInItem))
            .GroupBy(l => l.ClassJobId).Take(6).Select(g => (g.OrderByDescending(l => l.Level).First(), 1)).ToList();
        var needs = CraftPlanner.NeedsFor(leves, plan, true, false);
        ArtisanPlan Build(Func<uint, bool, int> have) => ArtisanPlan.Build(recipes, needs, _ => 100, have, intermediates: true);
        var full = Build((_, _) => 0);

        var bad = 0;
        void Check(string what, bool ok, string message)
        {
            if (!ok) bad++;
            Console.WriteLine($"{(ok ? "OK " : "BAD")} {what}: {message}");
        }

        const string name = "Leve Mammet: today Dec 31 + prerequisites";
        var at = new Fake();
        var lists = new ArtisanLists(at);
        var r = lists.Send(full, name, false);
        var sent = at.All.Values.Single().GetProperty("Recipes").EnumerateArray()
            .Select(e => (e.GetProperty("ID").GetUInt32(), e.GetProperty("Quantity").GetInt32())).ToList();
        Check("every craft in order, prerequisites first", r.Ok && full.Lines[0].Depth > 0 && full.Lines[^1].Final
            && sent.SequenceEqual(full.ToCraft.Select(l => (l.Recipe.Id, l.Crafts))), r.Message);
        r = lists.Send(full, name, false);
        Check("second click makes no copy", r.Ok && at.All.Count == 1, r.Message);
        var final = full.Lines[^1];
        var fewer = Build((id, _) => id == final.Recipe.ItemId ? 999 : 0);
        r = lists.Send(fewer, name, false);
        Check("a changed plan gets a numbered list", r.Ok && at.All.Count == 2 && at.Lists().ContainsValue(name + " 2"), r.Message);
        at.All.Clear();
        r = lists.Send(fewer, name, false);
        Check("deleted in Artisan: made again", r.Ok && at.All.Count == 1 && at.Lists().ContainsValue(name), r.Message);
        r = lists.Send(Build((_, _) => 9999), name, false);
        Check("nothing to craft: no list", r.Ok && at.All.Count == 1, r.Message);
        r = new ArtisanLists(new Fake { Refuses = true }).Send(full, name, false);
        Check("no list made is reported", !r.Ok, r.Message);
        r = new ArtisanLists(new Fake { Loaded = false }).Send(full, name, false);
        Check("not installed", !r.Ok, r.Message);
        return bad == 0 ? 0 : 1;
    }
}
