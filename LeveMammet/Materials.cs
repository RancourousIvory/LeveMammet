using System;
using System.Collections.Generic;
using System.Linq;

namespace LeveMammet;

/// <summary>A remaining leve that uses a material, and how many of it (crafted from scratch).</summary>
public sealed record MaterialUse(LeveInfo Leve, int Amount);

/// <summary>
/// Where-used index for tradecraft leves: every item in each leve's recipe tree (the turn-in item, its
/// intermediates and the raw materials under them), and which unfinished leves still use it. Crystals, shards and
/// clusters are left out: every recipe uses them.
/// </summary>
public sealed class MaterialIndex
{
    /// <summary>Leve id → item → amount, for unfinished leves.</summary>
    public Dictionary<uint, Dictionary<uint, int>> ByLeve { get; } = new();

    /// <summary>Item → unfinished leves that use it, lowest level first.</summary>
    public Dictionary<uint, List<MaterialUse>> Users { get; } = new();

    /// <summary>Item → how many finished leves used it. With no entry in <see cref="Users"/>, it's retired.</summary>
    public Dictionary<uint, int> DoneUsers { get; } = new();

    /// <summary>Every item in any tradecraft leve's tree, finished or not: the items the tooltip speaks about.</summary>
    public bool Knows(uint item) => Users.ContainsKey(item) || DoneUsers.ContainsKey(item);

    public bool StillNeeded(uint item) => Users.ContainsKey(item);

    /// <summary>Fire, Ice … Water shards, crystals and clusters (Item rows 2–19).</summary>
    public static bool IsCrystal(uint item) => item is >= 2 and <= 19;

    /// <summary>
    /// Everything one leve's turn-ins take, crafted from scratch: the turn-in item with the leve's own crafter's
    /// recipe, then each ingredient with <see cref="RecipeData.PickIngredient"/>, all the way down. Intermediates
    /// count as well as what they're made of, since holding either one is holding a leve material.
    /// </summary>
    public static Dictionary<uint, int> Expand(RecipeData recipes, LeveInfo leve, int turnIns, Func<uint, int> classLevel)
    {
        var need = new Dictionary<uint, int>();
        void Add(uint item, int count, bool turnIn, int depth)
        {
            if (count <= 0 || IsCrystal(item) || depth > 12)
                return;
            need[item] = need.GetValueOrDefault(item) + count;
            var r = turnIn ? recipes.Pick(item, leve.ClassJobId) : recipes.PickIngredient(item, classLevel);
            if (r == null)
                return;
            var crafts = (count + r.Yield - 1) / r.Yield;
            foreach (var (ing, amount) in r.Ingredients)
                Add(ing, amount * crafts, false, depth + 1);
        }
        if (leve.TurnInItem != 0 && leve.TurnInQty > 0)
            Add(leve.TurnInItem, leve.TurnInQty * Math.Max(1, turnIns), true, 0);
        return need;
    }

    /// <param name="leves">Tradecraft leves, (L) included.</param>
    /// <param name="unfinished">Whether a leve still has to be done (finished leves only count toward "retired").</param>
    /// <param name="turnIns">Turn-ins planned per leve (1 + the plan's profitable repeats).</param>
    public static MaterialIndex Build(RecipeData recipes, IEnumerable<LeveInfo> leves, Func<LeveInfo, bool> unfinished,
        Func<LeveInfo, int> turnIns, Func<uint, int> classLevel)
    {
        var idx = new MaterialIndex();
        foreach (var l in leves.Where(l => l.Kind == LeveKind.Trade && l.TurnInItem != 0))
        {
            if (!unfinished(l))
            {
                foreach (var item in Expand(recipes, l, 1, classLevel).Keys)
                    idx.DoneUsers[item] = idx.DoneUsers.GetValueOrDefault(item) + 1;
                continue;
            }
            var need = Expand(recipes, l, turnIns(l), classLevel);
            idx.ByLeve[l.Id] = need;
            foreach (var (item, amount) in need)
            {
                if (!idx.Users.TryGetValue(item, out var list))
                    idx.Users[item] = list = new();
                list.Add(new MaterialUse(l, amount));
            }
        }
        foreach (var list in idx.Users.Values)
            list.Sort((a, b) => a.Leve.Level != b.Leve.Level ? a.Leve.Level.CompareTo(b.Leve.Level) : a.Leve.Id.CompareTo(b.Leve.Id));
        return idx;
    }
}

/// <summary>One step of the material order: the material it retires and the leves that do it.</summary>
public sealed record RetireStep(uint Material, int RetireLevel, int Opened, List<LeveInfo> Leves);

/// <summary>Which material the order retires next.</summary>
public enum RetireRule
{
    /// <summary>Held materials first, the one the fewest leves stand between you and; then the lowest retire level.</summary>
    HeldFewestLeves,
    /// <summary>Held materials first, the one that retires at the lowest level; then fewest leves.</summary>
    HeldLowestLevel,
    /// <summary>Any material, the one that retires at the lowest level (ignores what you hold).</summary>
    LowestLevel,
}

/// <summary>
/// Orders tradecraft leves to get materials out of your bags early, across crafters:
/// <list type="number">
/// <item>Each material retires at the level of the highest-level unfinished leve that uses it. The material that
/// retires at the lowest level goes next.</item>
/// <item>Among those, the one whose leves bring in the fewest new materials (not held, and still needed by other
/// leves afterwards), then one you hold, then the one shared by the most leves.</item>
/// <item>All of its remaining leves follow, lowest level first, then the ones using more of what you hold, then
/// net gil per allowance, then by levemete.</item>
/// </list>
/// </summary>
public static class MaterialOrder
{
    public static List<RetireStep> Build(MaterialIndex idx, IEnumerable<LeveInfo> leves, Func<uint, int> held,
        Func<LeveInfo, int?> netPerAllowance, RetireRule rule = RetireRule.HeldFewestLeves)
    {
        var left = leves.Where(l => idx.ByLeve.ContainsKey(l.Id)).ToDictionary(l => l.Id);
        var users = new Dictionary<uint, HashSet<uint>>();
        foreach (var l in left.Values)
            foreach (var item in idx.ByLeve[l.Id].Keys)
            {
                if (!users.TryGetValue(item, out var set))
                    users[item] = set = new();
                set.Add(l.Id);
            }

        int HeldUse(LeveInfo l) => idx.ByLeve[l.Id].Keys.Count(m => held(m) > 0);

        int Opened(HashSet<uint> group)
        {
            var opened = 0;
            foreach (var m in group.SelectMany(id => idx.ByLeve[id].Keys).Distinct())
                if (held(m) <= 0 && users[m].Any(id => !group.Contains(id)))
                    opened++;
            return opened;
        }

        // Held materials some leve outside this set (an (L) leve, say) still uses can't be retired by this order.
        var blocked = idx.Users.Where(kv => kv.Value.Any(u => !left.ContainsKey(u.Leve.Id))).Select(kv => kv.Key).ToHashSet();

        var steps = new List<RetireStep>();
        while (left.Count > 0)
        {
            if (rule != RetireRule.LowestLevel)
            {
                var heldTargets = users.Where(kv => kv.Value.Count > 0 && held(kv.Key) > 0 && !blocked.Contains(kv.Key))
                    .Select(kv => (m: kv.Key, n: kv.Value.Count, lvl: kv.Value.Max(id => left[id].Level)))
                    .ToList();
                if (heldTargets.Count > 0)
                {
                    var pick = (rule == RetireRule.HeldFewestLeves
                            ? heldTargets.OrderBy(x => x.n).ThenBy(x => x.lvl)
                            : heldTargets.OrderBy(x => x.lvl).ThenBy(x => x.n))
                        .ThenByDescending(x => held(x.m)).ThenBy(x => x.m).First();
                    Take(pick.m, pick.lvl, 0);
                    continue;
                }
            }


            // Lowest retirement level first; ties are scored on new materials opened (the costly part, so only for ties).
            var minLevel = int.MaxValue;
            var ties = new List<uint>();
            foreach (var (m, set) in users)
            {
                if (set.Count == 0)
                    continue;
                var lvl = set.Max(id => left[id].Level);
                if (lvl < minLevel)
                {
                    minLevel = lvl;
                    ties.Clear();
                }
                if (lvl == minLevel)
                    ties.Add(m);
            }
            if (ties.Count == 0)
                break;
            var target = ties
                .Select(m => (m, opened: Opened(users[m])))
                .OrderBy(t => t.opened)
                .ThenByDescending(t => held(t.m) > 0)
                .ThenByDescending(t => users[t.m].Count)
                .ThenBy(t => t.m)
                .First();
            Take(target.m, minLevel, target.opened);
        }
        return steps;

        void Take(uint material, int level, int opened)
        {
            var group = users[material]
                .Select(id => left[id])
                .OrderBy(l => l.Level)
                .ThenByDescending(HeldUse)
                .ThenByDescending(l => netPerAllowance(l) ?? int.MinValue)
                .ThenBy(l => l.Levemete, StringComparer.Ordinal)
                .ThenBy(l => l.Id)
                .ToList();
            steps.Add(new RetireStep(material, level, opened, group));
            foreach (var l in group)
            {
                left.Remove(l.Id);
                foreach (var item in idx.ByLeve[l.Id].Keys)
                    users[item].Remove(l.Id);
            }
        }
    }

    public static List<LeveInfo> Flatten(IEnumerable<RetireStep> steps) => steps.SelectMany(s => s.Leves).ToList();
}
