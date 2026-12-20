using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace LeveMammet;

/// <summary>One recipe in an Artisan list: how many times to craft it, and for which leves.</summary>
public sealed record ArtisanLine(RecipeInfo Recipe, string Item, int Crafts, int Needed, int Have, bool Final, bool Hq,
    bool AboveLevel, int Depth, List<string> Leves);

/// <summary>An ingredient no recipe makes (gathered, bought or a crystal), and how many the list uses.</summary>
public sealed record RawLine(uint ItemId, string Item, int Needed, int Have);

/// <summary>
/// A crafting list for Artisan. Unlike Teamcraft, Artisan crafts exactly the recipes listed, in list order,
/// so this expands the intermediates itself (optionally) and orders them deepest first.
/// </summary>
public sealed class ArtisanPlan
{
    public List<ArtisanLine> Lines { get; init; } = new();
    public List<RawLine> Raw { get; init; } = new();
    public List<string> NoRecipe { get; init; } = new();

    public IEnumerable<ArtisanLine> ToCraft => Lines.Where(l => l.Crafts > 0);
    public int Crafts => ToCraft.Sum(l => l.Crafts);
    public bool IsEmpty => !ToCraft.Any();

    /// <summary>
    /// The list in Artisan's own export format (NewCraftingList as JSON), for Crafting Lists → "Import List From
    /// Clipboard (Artisan Export)". ListItem.ID is a Recipe row and Quantity a number of crafts. Artisan parses
    /// it with Newtonsoft and MissingMemberHandling.Error, so only fields NewCraftingList has may appear.
    /// </summary>
    public string ToJson(string name, bool skipIfEnough)
    {
        var recipes = ToCraft
            .Select(l => new
            {
                ID = l.Recipe.Id,
                Quantity = l.Crafts,
                // NQOnly lets Artisan quick-synth; only for turn-ins that don't need HQ.
                ListItemOptions = new { NQOnly = l.Final && !l.Hq, Skipping = false },
            })
            .ToList();
        return JsonSerializer.Serialize(new
        {
            ID = 0,
            Name = name,
            Recipes = recipes,
            ExpandedList = recipes.SelectMany(r => Enumerable.Repeat(r.ID, r.Quantity)).ToList(),
            SkipIfEnough = skipIfEnough,
            SkipLiteral = false,
            Materia = false,
            Repair = false,
            RepairPercent = 50,
            AddAsQuickSynth = false,
            TidyAfter = true,
            OnlyRestockNonCrafted = false,
            IsPremade = false,
        });
    }

    /// <summary>
    /// Expands turn-in items into crafts. With <paramref name="intermediates"/>, every ingredient that has a
    /// recipe is crafted too, all the way down. <paramref name="have"/> (item, hq) → count carried is subtracted
    /// at each step: HQ turn-ins count only HQ items, everything else counts both.
    /// </summary>
    /// <param name="craftIngredient">With intermediates: which ingredients to craft (the plan's buy/craft choice);
    /// the others are left to buy. Null: every ingredient that has a recipe.</param>
    public static ArtisanPlan Build(RecipeData recipes, IEnumerable<CraftNeed> needs, Func<uint, int> classLevel,
        Func<uint, bool, int> have, bool intermediates, Func<uint, bool>? craftIngredient = null)
    {
        var demand = new Dictionary<uint, int>();
        var hqItems = new HashSet<uint>();
        var heldNq = new Dictionary<uint, int>(); // NQ promised to leves you can already hand in
        var leves = new Dictionary<uint, List<string>>();
        var finals = new Dictionary<uint, uint>(); // turn-in item → leve's crafter
        var noRecipe = new List<string>();

        foreach (var n in needs.Where(n => n.Count > 0))
        {
            if (!recipes.ByItem.ContainsKey(n.ItemId))
            {
                noRecipe.Add($"{recipes.Name(n.ItemId)} ({n.Leve})");
                continue;
            }
            demand[n.ItemId] = demand.GetValueOrDefault(n.ItemId) + n.Count;
            if (n.Hq) hqItems.Add(n.ItemId);
            heldNq[n.ItemId] = heldNq.GetValueOrDefault(n.ItemId) + n.HeldNq;
            finals.TryAdd(n.ItemId, n.ClassJobId);
            if (!leves.TryGetValue(n.ItemId, out var l)) leves[n.ItemId] = l = new();
            l.Add(n.Leve);
        }

        // Depth = longest path from a turn-in item, so each item is processed after everything that uses it.
        var chosen = new Dictionary<uint, RecipeInfo>();
        var depth = new Dictionary<uint, int>();
        void Visit(uint item, int d)
        {
            if (d > 12 || (depth.TryGetValue(item, out var old) && old >= d))
                return;
            var r = chosen.TryGetValue(item, out var c) ? c
                : finals.TryGetValue(item, out var cj) ? recipes.Pick(item, cj)
                : recipes.PickIngredient(item, classLevel);
            if (r == null)
                return;
            chosen[item] = r;
            depth[item] = d;
            if (intermediates)
                foreach (var (ing, _) in r.Ingredients)
                    if (recipes.ByItem.ContainsKey(ing) && (craftIngredient?.Invoke(ing) ?? true))
                        Visit(ing, d + 1);
        }
        foreach (var item in finals.Keys)
            Visit(item, 0);

        var lines = new List<ArtisanLine>();
        var raw = new Dictionary<uint, int>();
        foreach (var item in depth.OrderBy(kv => kv.Value).Select(kv => kv.Key))
        {
            var r = chosen[item];
            var need = demand.GetValueOrDefault(item);
            var hq = hqItems.Contains(item);
            var carried = hq ? have(item, true) + heldNq.GetValueOrDefault(item) : have(item, false) + have(item, true);
            var crafts = (Math.Max(0, need - carried) + r.Yield - 1) / r.Yield;
            lines.Add(new ArtisanLine(r, recipes.Name(item), crafts, need, carried, finals.ContainsKey(item), hq,
                classLevel(r.ClassJobId) < r.Level, depth[item], leves.GetValueOrDefault(item) ?? new()));

            foreach (var (ing, amount) in r.Ingredients)
            {
                var total = amount * crafts;
                if (intermediates && depth.ContainsKey(ing))
                    demand[ing] = demand.GetValueOrDefault(ing) + total;
                else
                    raw[ing] = raw.GetValueOrDefault(ing) + total;
            }
        }

        return new ArtisanPlan
        {
            // Deepest intermediates first (Artisan crafts in list order and doesn't re-sort imports);
            // turn-in items last, grouped by crafter.
            Lines = lines.Where(l => l.Needed > 0)
                .OrderByDescending(l => l.Depth).ThenBy(l => l.Recipe.ClassJobId).ThenBy(l => l.Recipe.Level)
                .ToList(),
            Raw = raw.Where(kv => kv.Value > 0)
                .Select(kv => new RawLine(kv.Key, recipes.Name(kv.Key), kv.Value, have(kv.Key, false) + have(kv.Key, true)))
                .OrderBy(r => r.Item)
                .ToList(),
            NoRecipe = noRecipe,
        };
    }
}
