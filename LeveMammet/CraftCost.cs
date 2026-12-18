using System;
using System.Collections.Generic;
using System.Linq;

namespace LeveMammet;

/// <summary>
/// One part of getting an item: taken from what you hold (free), bought on the market or from a vendor, or crafted
/// (Cost is then what its ingredients cost). Depth 0 is the turn-in item.
/// </summary>
public sealed record CraftStep(uint Item, int Qty, string How, double Cost, string? World, int Depth);

/// <summary>
/// What crafting an item costs: each ingredient comes from what you hold first (free), then from the cheaper of
/// buying it (market, either quality, or an NPC vendor) or crafting it, all the way down. Ingredients are only
/// crafted with recipes your class levels allow.
/// </summary>
public sealed class CraftCoster
{
    public const int MaxDepth = 12;

    /// <summary>A craft counts as HQ when your crafter is this many levels above the recipe (Artisan HQs those reliably).</summary>
    public const int HqMargin = 10;

    private readonly RecipeData recipes;
    private readonly MarketStore market;
    private readonly IReadOnlyDictionary<uint, int> vendors;
    private readonly Func<uint, int> classLevel;

    /// <summary>Item → count held (bags, saddlebag, retainers). Every row's craft can use all of it.</summary>
    public IReadOnlyDictionary<uint, int> Held { get; }

    public CraftCoster(RecipeData recipes, MarketStore market, IReadOnlyDictionary<uint, int> vendors,
        Func<uint, int> classLevel, IReadOnlyDictionary<uint, int> held)
    {
        this.recipes = recipes;
        this.market = market;
        this.vendors = vendors;
        this.classLevel = classLevel;
        Held = held;
    }

    /// <summary>Every item below these turn-ins, in every recipe for them, all the way down: what to price and count.</summary>
    public static HashSet<uint> TreeItems(RecipeData recipes, IEnumerable<uint> tops)
    {
        var seen = new HashSet<uint>();
        var stack = new Stack<(uint Item, int Depth)>();
        foreach (var top in tops.Distinct())
            if (recipes.ByItem.TryGetValue(top, out var list))
                foreach (var r in list)
                    foreach (var (ing, _) in r.Ingredients)
                        stack.Push((ing, 1));
        while (stack.Count > 0)
        {
            var (item, d) = stack.Pop();
            if (d > MaxDepth || !seen.Add(item))
                continue;
            if (recipes.ByItem.TryGetValue(item, out var list))
                foreach (var r in list)
                    foreach (var (ing, _) in r.Ingredients)
                        stack.Push((ing, d + 1));
        }
        return seen;
    }

    /// <summary>The same prices and levels with nothing held: what crafting costs once your stock runs out.</summary>
    public CraftCoster WithoutHeld() => new(recipes, market, vendors, classLevel, new Dictionary<uint, int>());

    public bool CanCraft(RecipeInfo r) => !r.Expert && classLevel(r.ClassJobId) >= r.Level;

    /// <summary>The leve's crafter's recipe for its turn-in item, if you can craft it.</summary>
    public RecipeInfo? TopRecipe(uint item, uint classJob) =>
        recipes.Pick(item, classJob) is { } r && CanCraft(r) ? r : null;

    public bool CraftsHq(RecipeInfo r) => r.CanHq && classLevel(r.ClassJobId) >= r.Level + HqMargin;

    /// <summary>The cheapest way to buy <paramref name="qty"/>: the market (either quality) or an NPC vendor.</summary>
    public (double Unit, string How, string? World)? Buy(uint item, int qty)
    {
        (double Unit, string How, string? World)? best = null;
        var p = market.Dc.GetValueOrDefault(item.ToString());
        foreach (var hq in new[] { false, true })
            if (Scorer.UnitPrice(p, hq, qty).Price is { } u && (best == null || u < best.Value.Unit))
                best = (u, "market", Scorer.CheapestWorld(p, hq));
        if (vendors.TryGetValue(item, out var vp) && (best == null || vp < best.Value.Unit))
            best = (vp, "vendor", null);
        return best;
    }

    /// <summary>
    /// What crafting <paramref name="qty"/> of the recipe's item costs, or null when some ingredient can't be held,
    /// bought or crafted. <paramref name="taken"/> counts what's already been taken from <see cref="Held"/> (shared
    /// across calls, e.g. a whole batch); <paramref name="steps"/> gets how each part is got.
    /// </summary>
    public double? Craft(RecipeInfo r, int qty, Dictionary<uint, int> taken, List<CraftStep> steps, int depth = 0)
    {
        var crafts = (qty + r.Yield - 1) / r.Yield;
        var at = steps.Count;
        steps.Add(new CraftStep(r.ItemId, qty, "craft", 0, null, depth));
        double total = 0;
        foreach (var (ing, amount) in r.Ingredients)
        {
            var c = Obtain(ing, amount * crafts, taken, steps, depth + 1);
            if (c == null)
                return null;
            total += c.Value;
        }
        steps[at] = steps[at] with { Cost = total };
        return total;
    }

    private double? Obtain(uint item, int qty, Dictionary<uint, int> taken, List<CraftStep> steps, int depth)
    {
        var left = Held.GetValueOrDefault(item) - taken.GetValueOrDefault(item);
        var use = Math.Min(Math.Max(left, 0), qty);
        if (use > 0)
        {
            taken[item] = taken.GetValueOrDefault(item) + use;
            steps.Add(new CraftStep(item, use, "held", 0, null, depth));
            qty -= use;
        }
        if (qty == 0)
            return 0;

        var buy = Buy(item, qty);
        if (depth < MaxDepth && recipes.PickIngredient(item, classLevel) is { } r && CanCraft(r))
        {
            var tryTaken = new Dictionary<uint, int>(taken);
            var trySteps = new List<CraftStep>();
            if (Craft(r, qty, tryTaken, trySteps, depth) is { } cost && (buy == null || cost < buy.Value.Unit * qty))
            {
                foreach (var (k, v) in tryTaken)
                    taken[k] = v;
                steps.AddRange(trySteps);
                return cost;
            }
        }
        if (buy == null)
            return null;
        steps.Add(new CraftStep(item, qty, buy.Value.How, buy.Value.Unit * qty, buy.Value.World, depth));
        return buy.Value.Unit * qty;
    }
}
