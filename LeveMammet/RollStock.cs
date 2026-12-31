using System;
using System.Collections.Generic;
using System.Linq;

namespace LeveMammet;

/// <summary>
/// What your orchestrion rolls take, from Music Mammet's inks and blank rolls down to the materials for the ones you're
/// short of. Several alchemist leves turn in those inks, and many other leves use the same sands, bloods and logs.
/// </summary>
/// <param name="Needed">Item → how many the rolls take: the inks and blank rolls, and the materials to craft the missing ones.</param>
/// <param name="SetAside">Item → how many of those you hold, which leves must leave alone.</param>
public sealed record RollStock(IReadOnlyDictionary<uint, int> Needed, IReadOnlyDictionary<uint, int> SetAside)
{
    public static readonly RollStock None = new(new Dictionary<uint, int>(), new Dictionary<uint, int>());

    /// <param name="wanted">Inks and blank rolls the rolls take, before subtracting what you hold.</param>
    /// <param name="held">Bags, saddlebag and retainers together.</param>
    /// <param name="fromVendor">Items an NPC sells for gil: missing ones are bought, as Music Mammet's shopping list says.</param>
    public static RollStock Build(RecipeData recipes, IReadOnlyDictionary<uint, int> wanted, Func<uint, int> held,
        Func<uint, bool> fromVendor, Func<uint, int> classLevel)
    {
        var needed = new Dictionary<uint, int>();
        var aside = new Dictionary<uint, int>();
        // Crafts of one recipe are rounded up once for all its items at each level, so go level by level.
        var level = wanted.Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
        for (var depth = 0; level.Count > 0 && depth <= CraftCoster.MaxDepth; depth++)
        {
            var next = new Dictionary<uint, int>();
            foreach (var (item, amount) in level.OrderBy(kv => kv.Key))
            {
                if (MaterialIndex.IsCrystal(item))
                    continue;
                needed[item] = needed.GetValueOrDefault(item) + amount;
                var use = Math.Clamp(held(item) - aside.GetValueOrDefault(item), 0, amount);
                if (use > 0)
                    aside[item] = aside.GetValueOrDefault(item) + use;
                var missing = amount - use;
                if (missing == 0 || fromVendor(item) || recipes.PickIngredient(item, classLevel) is not { } r)
                    continue;
                var crafts = (missing + r.Yield - 1) / r.Yield;
                foreach (var (ing, n) in r.Ingredients)
                    next[ing] = next.GetValueOrDefault(ing) + n * crafts;
            }
            level = next;
        }
        return new RollStock(needed, aside);
    }

    /// <summary>What's left for leves of a total held.</summary>
    public int Free(uint item, int total) => Math.Max(0, total - SetAside.GetValueOrDefault(item));

    /// <summary>
    /// What's left for leves in one place, by quality. What you keep elsewhere is set aside first, then NQ before HQ
    /// (rolls take either, and leves pay more for HQ).
    /// </summary>
    /// <param name="here">Count in this place by item and quality.</param>
    /// <param name="total">Count everywhere, both qualities. When it reads lower than this place (it's counted once a
    /// minute), this place's own count is used.</param>
    public Func<uint, bool, int> FreeHere(Func<uint, bool, int> here, Func<uint, int> total) => (item, hq) =>
    {
        var count = here(item, hq);
        if (count == 0 || !SetAside.TryGetValue(item, out var aside))
            return count;
        int nq = here(item, false), all = nq + here(item, true);
        var keep = Math.Max(0, aside - Math.Max(0, total(item) - all));
        return hq ? Math.Max(0, count - Math.Max(0, keep - nq)) : Math.Max(0, nq - keep);
    };

    public bool SameAs(RollStock other) => Same(Needed, other.Needed) && Same(SetAside, other.SetAside);

    public static bool Same(IReadOnlyDictionary<uint, int> a, IReadOnlyDictionary<uint, int> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);
}
