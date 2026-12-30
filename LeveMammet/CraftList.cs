using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace LeveMammet;

/// <summary>One crafting recipe from the game's Recipe sheet.</summary>
public sealed record RecipeInfo(uint Id, uint ItemId, int Yield, uint ClassJobId, int Level, bool Expert,
    (uint Item, int Amount)[] Ingredients, bool CanHq = true);

/// <summary>Recipes by result item, and item names, read once from the game data.</summary>
public sealed class RecipeData
{
    private readonly ExcelSheet<Item> items;
    public Dictionary<uint, List<RecipeInfo>> ByItem { get; } = new();

    public RecipeData(ISheets sheets)
    {
        items = sheets.Sheet<Item>();
        foreach (var r in sheets.Sheet<Recipe>())
        {
            var item = r.ItemResult.RowId;
            if (item == 0 || r.CraftType.RowId > 7)
                continue;
            var ingredients = new List<(uint, int)>();
            for (var i = 0; i < r.Ingredient.Count; i++)
                if (r.Ingredient[i].RowId != 0 && r.AmountIngredient[i] > 0)
                    ingredients.Add((r.Ingredient[i].RowId, r.AmountIngredient[i]));
            var info = new RecipeInfo(r.RowId, item, Math.Max((int)r.AmountResult, 1), LeveData.CRP + r.CraftType.RowId,
                r.RecipeLevelTable.ValueNullable?.ClassJobLevel ?? 0, r.IsExpert, ingredients.ToArray(), r.CanHq);
            if (!ByItem.TryGetValue(item, out var list))
                ByItem[item] = list = new();
            list.Add(info);
        }
    }

    public string Name(uint itemId) =>
        items.TryGetRow(itemId, out var it) ? it.Name.ExtractText() : $"Item {itemId}";

    /// <summary>The leve's own crafter's recipe for an item, or the first one if that crafter has none.</summary>
    public RecipeInfo? Pick(uint itemId, uint classJob) =>
        ByItem.TryGetValue(itemId, out var list) ? list.FirstOrDefault(r => r.ClassJobId == classJob) ?? list[0] : null;

    /// <summary>
    /// The recipe for an ingredient: the non-expert recipe of the crafter you have highest above the recipe
    /// level, or the lowest-level one if you can make none yet.
    /// </summary>
    public RecipeInfo? PickIngredient(uint itemId, Func<uint, int> classLevel)
    {
        if (!ByItem.TryGetValue(itemId, out var list))
            return null;
        return list.Where(r => !r.Expert)
                   .OrderByDescending(r => classLevel(r.ClassJobId) >= r.Level)
                   .ThenByDescending(r => classLevel(r.ClassJobId) - r.Level)
                   .FirstOrDefault()
               ?? list[0];
    }
}

/// <summary>An item a leve needs turned in. <see cref="HeldNq"/>: NQ ones you hold that go to this leve, which count even
/// where the rest should be HQ.</summary>
public sealed record CraftNeed(uint ItemId, int Count, bool Hq, uint ClassJobId, string Leve, int HeldNq = 0);

/// <summary>One turn-in item for the list: how many to make (after what you carry) and for which leves.</summary>
public sealed record CraftLine(RecipeInfo Recipe, string Item, int Needed, int Have, bool Hq, bool AboveLevel, List<string> Leves)
{
    public int ToMake => Math.Max(0, Needed - Have);
}

public sealed class CraftPlan
{
    public List<CraftLine> Lines { get; init; } = new();

    /// <summary>Turn-in items with no recipe at all (shouldn't happen for tradecraft leves).</summary>
    public List<string> NoRecipe { get; init; } = new();

    public IEnumerable<CraftLine> ToMake => Lines.Where(l => l.ToMake > 0);
    public int Items => ToMake.Sum(l => l.ToMake);
    public bool IsEmpty => !ToMake.Any();

    /// <summary>The Teamcraft desktop app's link scheme: it routes teamcraft:///import/&lt;code&gt; to its own /import page.</summary>
    public const string TeamcraftAppImport = "teamcraft:///import/";
    public const string TeamcraftWebImport = "https://ffxivteamcraft.com/import/";

    /// <summary>
    /// A Teamcraft import link: base64 of "itemId,recipeId,amount;…" (the format Teamcraft's /import page
    /// decodes; amount is items, not crafts). Teamcraft works out the intermediates, materials and crystals.
    /// The recipe id picks the leve's own crafter when several crafters can make the item.
    /// <paramref name="app"/>: open it in the Teamcraft desktop app instead of the website.
    /// </summary>
    public string ToTeamcraftLink(bool app = true) => (app ? TeamcraftAppImport : TeamcraftWebImport) + TeamcraftCode();

    public string TeamcraftCode()
    {
        var rows = string.Join(";", ToMake.Select(l => $"{l.Recipe.ItemId},{l.Recipe.Id},{l.ToMake}"));
        // Percent-encode the base64: a '/' would split the /import/<code> route. Teamcraft URL-decodes it first.
        return Uri.EscapeDataString(Convert.ToBase64String(Encoding.UTF8.GetBytes(rows)));
    }

    /// <summary>Whether the Teamcraft desktop app has registered its teamcraft:// links on this PC.</summary>
    public static bool TeamcraftAppInstalled()
    {
        try
        {
#pragma warning disable CA1416 // Windows only; under Wine the lookup fails and we say so.
            using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"teamcraft\shell\open\command");
            return key?.GetValue(null) is string { Length: > 0 };
#pragma warning restore CA1416
        }
        catch
        {
            return false;
        }
    }
}

public static class CraftPlanner
{
    /// <summary>
    /// Adds up turn-in items across leves and subtracts what you carry (<paramref name="have"/>: item, hq → count).
    /// HQ turn-ins count only HQ items; everything else counts both.
    /// </summary>
    public static CraftPlan Build(RecipeData recipes, IEnumerable<CraftNeed> needs, Func<uint, int> classLevel,
        Func<uint, bool, int> have)
    {
        var lines = new List<CraftLine>();
        var noRecipe = new List<string>();
        foreach (var g in needs.Where(n => n.Count > 0).GroupBy(n => n.ItemId))
        {
            var first = g.First();
            if (recipes.Pick(g.Key, first.ClassJobId) is not { } r)
            {
                noRecipe.AddRange(g.Select(n => $"{recipes.Name(n.ItemId)} ({n.Leve})"));
                continue;
            }
            var hq = g.Any(n => n.Hq);
            var carried = hq ? have(g.Key, true) + g.Sum(n => n.HeldNq) : have(g.Key, false) + have(g.Key, true);
            lines.Add(new CraftLine(r, recipes.Name(g.Key), g.Sum(n => n.Count), carried, hq,
                classLevel(r.ClassJobId) < r.Level, g.Select(n => n.Leve).ToList()));
        }
        return new CraftPlan
        {
            Lines = lines.OrderBy(l => LeveData.Crafters.ToList().IndexOf(l.Recipe.ClassJobId)).ThenBy(l => l.Recipe.Level).ToList(),
            NoRecipe = noRecipe,
        };
    }

    /// <summary>
    /// Turn-in needs for tradecraft leves: one per leve, for 1 + its profitable repeat turn-ins (from the scored plan).
    /// HQ when the plan says HQ, or <paramref name="hqWithoutPlan"/> for leves it has no data for.
    /// </summary>
    /// <summary>
    /// The leves a crafting list covers when it's capped at the allowances you have: leves already in the
    /// journal first (accepted, so they cost nothing more), then up to <paramref name="allowances"/> new leves in
    /// the tradecraft order of today's leves — levemete by levemete, lowest level first, leves you can buy items
    /// for before "craft it" ones, then net gil per allowance. <paramref name="allowances"/> below 0 means no cap.
    /// </summary>
    /// <param name="order">The order to take new leves in (e.g. the material order); null = <see cref="LevelOrder"/>.</param>
    /// <param name="ready">Leves you can already hand in: they use your next allowances, so they go before the order.</param>
    /// <param name="listed">Leves that use an item on the "use first" list: after the ready ones, before the order.</param>
    public static List<(LeveInfo Leve, int Times)> PickLeves(IEnumerable<LeveInfo> candidates, IReadOnlyCollection<uint> journal,
        int allowances, PlanFile plan, IReadOnlyList<LeveInfo>? order = null, IReadOnlyList<TurnIn>? ready = null,
        IReadOnlyList<LeveInfo>? listed = null)
    {
        var all = candidates.ToList();
        var picked = all.Where(l => journal.Contains(l.Id)).Select(l => (l, 1)).ToList();
        var freshSet = all.Where(l => !journal.Contains(l.Id)).ToList();
        IEnumerable<LeveInfo> fresh;
        if (order == null)
            fresh = LevelOrder(freshSet, plan);
        else
        {
            var rank = new Dictionary<uint, int>();
            for (var i = 0; i < order.Count; i++)
                rank.TryAdd(order[i].Id, i);
            // Leves the order doesn't cover (shouldn't happen) go last, in level order.
            fresh = freshSet.Where(l => rank.ContainsKey(l.Id)).OrderBy(l => rank[l.Id])
                .Concat(LevelOrder(freshSet.Where(l => !rank.ContainsKey(l.Id)), plan));
        }
        if (listed is { Count: > 0 })
        {
            var rank = new Dictionary<uint, int>();
            for (var i = 0; i < listed.Count; i++)
                rank.TryAdd(listed[i].Id, i);
            fresh = fresh.OrderBy(l => rank.GetValueOrDefault(l.Id, int.MaxValue)); // stable, like the next one
        }
        if (ready is { Count: > 0 })
        {
            var rank = new Dictionary<uint, int>();
            for (var i = 0; i < ready.Count; i++)
                rank.TryAdd(ready[i].Leve.Id, i);
            fresh = fresh.OrderBy(l => rank.GetValueOrDefault(l.Id, int.MaxValue)); // stable: the rest keep their order
        }
        picked.AddRange((allowances < 0 ? fresh : fresh.Take(allowances)).Select(l => (l, 1)));
        return picked;
    }

    /// <summary>
    /// The level order (the tradecraft order before the material order): levemete by levemete, lowest level first,
    /// leves you can buy items for before "craft it" ones, then net gil per allowance.
    /// </summary>
    public static IEnumerable<LeveInfo> LevelOrder(IEnumerable<LeveInfo> leves, PlanFile plan) =>
        leves.OrderBy(l => l.Level)
            .GroupBy(l => $"{l.Levemete}, {l.Place} ({l.X:0.0}, {l.Y:0.0})")
            .SelectMany(g => g.OrderBy(l => l.Level)
                .ThenBy(l => plan[l.Id]?.CraftIt == true ? 1 : 0)
                .ThenByDescending(l => plan[l.Id]?.NetPerAllowance ?? int.MinValue));

    /// <summary>
    /// Average gil per allowance of the first <paramref name="n"/> leves of two orders, for "how much gil does the
    /// material order give up". Gross (what the leves pay, HQ where the plan turns in HQ): the plan's net uses market
    /// prices, which for "craft it" leves are far above what crafting from your own materials costs.
    /// </summary>
    public static (double First, double Second) CompareGil(IEnumerable<LeveInfo> first, IEnumerable<LeveInfo> second, int n, PlanFile plan)
    {
        double Avg(IEnumerable<LeveInfo> order)
        {
            var take = order.Take(n).ToList();
            return take.Count == 0 ? 0 : take.Average(l => (double)(plan[l.Id]?.GrossPerAllowance ?? 0));
        }
        return (Avg(first), Avg(second));
    }

    /// <param name="ready">Leves you can already hand in: the turn-ins you hold count in either quality, so only the
    /// missing ones are crafted.</param>
    /// <param name="rows">The plan rows to use instead of <paramref name="plan"/>'s (today's leves, where the gil leve has its own).</param>
    public static List<CraftNeed> NeedsFor(IEnumerable<(LeveInfo Leve, int Times)> leves, PlanFile plan, bool hqWithoutPlan,
        bool onlyCraftIt, IReadOnlyDictionary<uint, TurnIn>? ready = null, RepeatRule? rule = null,
        IReadOnlyDictionary<uint, PlanRow>? rows = null)
    {
        var list = new List<CraftNeed>();
        foreach (var (l, times) in leves)
        {
            if (l.Kind != LeveKind.Trade || l.TurnInItem == 0 || l.TurnInQty == 0)
                continue;
            var p = rows?.GetValueOrDefault(l.Id) ?? plan[l.Id];
            if (onlyCraftIt && p?.CraftIt != true)
                continue;
            var turnIns = rule == null || !ReferenceEquals(p, plan[l.Id]) ? 1 + (p?.ExtraTurnIns ?? 0) : rule.Wanted(l);
            var hq = p != null && p.Mode is "HQ" or "NQ" ? p.Hq : hqWithoutPlan;
            if (ready != null && ready.TryGetValue(l.Id, out var t))
            {
                var missing = Math.Max(0, turnIns - t.Times);
                list.Add(new CraftNeed(l.TurnInItem, (t.Times + missing) * l.TurnInQty, missing > 0 && hq, l.ClassJobId, l.Name,
                    t.NqTimes * l.TurnInQty));
                continue;
            }
            list.Add(new CraftNeed(l.TurnInItem, l.TurnInQty * turnIns * times, hq, l.ClassJobId, l.Name));
        }
        return list;
    }
}
