using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lumina.Excel.Sheets;

namespace LeveMammet;

/// <summary>One item for the Allagan Tools list: what it is, how many you hold, and which finished leves used it.</summary>
public sealed record RetiredItem(uint ItemId, string Name, int Held, int DoneLeves);

/// <summary>
/// The "no longer needed" list for Allagan Tools: materials you hold that only finished leves used (none left to do
/// needs them) and that no submersible part takes, directly or through its recipes. Crystals are left out.
/// Allagan Tools has no way to add items to a filter from another plugin, and its own conditions can't tell
/// finished leves from unfinished ones, so the list is written into its config as a curated list.
/// </summary>
public static class AllaganFilter
{
    public const string ListName = "Leve Mammet: retired leve materials";
    private const int CuratedListType = 32;  // Allagan Tools FilterType.CuratedList

    /// <summary>
    /// Item ids in our curated list as Allagan Tools last saved it (either key name), or null when the list isn't there.
    /// </summary>
    public static List<uint>? SavedItems(string configPath)
    {
        var root = JsonNode.Parse(File.ReadAllText(configPath));
        var list = (root?["FilterConfigurations"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(f => (string?)f["Name"] == ListName && (int?)f["FilterType"] == CuratedListType);
        if (list == null)
            return null;
        return (list["CuratedItems"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Select(o => (uint?)(o["iid"] ?? o["ItemId"]) ?? 0).ToList();
    }

    /// <summary>Names of every other list in Allagan Tools' config, to check none is lost by a write.</summary>
    public static List<string> OtherListNames(string configPath) =>
        (JsonNode.Parse(File.ReadAllText(configPath))?["FilterConfigurations"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Select(f => (string?)f["Name"] ?? "").Where(n => n != ListName).ToList();

    /// <summary>ItemUICategory "Medicine": Craftsman's Draughts (used to HQ leve turn-ins), tinctures, potions.</summary>
    public const uint MedicineCategory = 44;

    /// <summary>Items never put on the list however finished their leves are: every draught and other medicine.</summary>
    public static HashSet<uint> NeverList(ISheets sheets) =>
        sheets.Sheet<Item>().Where(i => i.ItemUICategory.RowId == MedicineCategory).Select(i => i.RowId).ToHashSet();

    /// <summary>What submersibles use besides parts: Magitek Repair Materials (crafted from dark matter) and Ceruleum Tanks
    /// (bought with company credits; no recipe).</summary>
    public static readonly uint[] SubmarineSupplies = [10373, 10155];

    /// <summary>Items in submersible part company crafts (hull, stern, bow, bridge), the repair materials and ceruleum
    /// tanks submersibles run on, and everything their recipes take.</summary>
    public static HashSet<uint> SubmarineMaterials(ISheets sheets, RecipeData recipes)
    {
        var types = sheets.Sheet<CompanyCraftType>()
            .Where(t => t.Name.ExtractText().StartsWith("Submersible", StringComparison.OrdinalIgnoreCase))
            .Select(t => t.RowId).ToHashSet();
        var direct = new HashSet<uint>();
        foreach (var seq in sheets.Sheet<CompanyCraftSequence>())
        {
            if (seq.ResultItem.RowId == 0 || !types.Contains(seq.CompanyCraftType.RowId))
                continue;
            foreach (var part in seq.CompanyCraftPart)
                if (part.RowId != 0 && part.ValueNullable is { } p)
                    foreach (var proc in p.CompanyCraftProcess)
                        if (proc.RowId != 0 && proc.ValueNullable is { } pr)
                            foreach (var supply in pr.SupplyItem)
                                if (supply.RowId != 0 && supply.ValueNullable?.Item.RowId is { } item and not 0)
                                    direct.Add(item);
        }
        direct.UnionWith(SubmarineSupplies);
        return WithIngredients(recipes, direct);
    }

    /// <summary>
    /// Dawntrail's most used foods (from the "Dawntrail top food usage" guide, 2026-12-17): current raid food, the
    /// crafting CP foods and the gathering foods. Vegetable Soup and Tacos de Carne Asada were left out as outdated.
    /// </summary>
    public static readonly (uint Id, string Name)[] TopFoods =
    [
        (49240, "Caramel Popcorn"), (49245, "Rock-fisted Popoto Stew"), (49246, "Rock-fisted Popoto Salad"),
        (49243, "Rroneek au Gratin"), (49239, "Nachos"), (49248, "Quahog Chowder"), (49247, "Clam Cake"),
        (49241, "Prune Ponzecake"),
        (46253, "All i Pebre"), (44842, "Ceviche"), (44091, "Rroneek Steak"), (36060, "Tsai tou Vounou"),
        (46254, "Goldentail Pie"), (44843, "Cloudsail Meuniere"), (44078, "Nasi Goreng"), (44103, "Stuffed Peppers"),
    ];

    /// <summary>The top foods and everything their recipes take, all the way down.</summary>
    public static HashSet<uint> FoodMaterials(RecipeData recipes) => WithIngredients(recipes, TopFoods.Select(f => f.Id));

    /// <summary>These items and every ingredient of every recipe for them, all the way down.</summary>
    private static HashSet<uint> WithIngredients(RecipeData recipes, IEnumerable<uint> roots)
    {
        var all = new HashSet<uint>(roots);
        var stack = new Stack<(uint Item, int Depth)>(all.Select(i => (i, 0)));
        while (stack.Count > 0)
        {
            var (item, d) = stack.Pop();
            if (d > CraftCoster.MaxDepth || !recipes.ByItem.TryGetValue(item, out var list))
                continue;
            foreach (var r in list)
                foreach (var (ing, _) in r.Ingredients)
                    if (all.Add(ing))
                        stack.Push((ing, d + 1));
        }
        return all;
    }

    /// <summary>Held leve materials no unfinished leve needs and no submersible part uses, most held first.
    /// <paramref name="keep"/> (see <see cref="NeverList"/>) and crystals are never listed.</summary>
    public static List<RetiredItem> Retired(MaterialIndex idx, Func<uint, int> held, IReadOnlySet<uint> keep, Func<uint, string> name) =>
        idx.DoneUsers
            .Where(kv => !idx.StillNeeded(kv.Key) && !MaterialIndex.IsCrystal(kv.Key) && !keep.Contains(kv.Key) && held(kv.Key) > 0)
            .Select(kv => new RetiredItem(kv.Key, name(kv.Key), held(kv.Key), kv.Value))
            .OrderByDescending(r => r.Held).ThenBy(r => r.Name)
            .ToList();

    /// <summary>
    /// Writes the list into Allagan Tools' config (InventoryTools.json) as a curated list named <see cref="ListName"/>:
    /// replaces its items if it exists, else adds it, with the table columns of your first search filter. Only call
    /// this while Allagan Tools isn't loaded (it saves its config when it unloads). The previous file is kept as
    /// <paramref name="backupPath"/>. Returns "added" or "updated".
    /// </summary>
    public static string WriteCuratedList(string configPath, string backupPath, IReadOnlyList<RetiredItem> items)
    {
        var text = File.ReadAllText(configPath);
        var root = JsonNode.Parse(text)!.AsObject();
        var filters = root["FilterConfigurations"] as JsonArray
                      ?? throw new InvalidDataException("No FilterConfigurations in Allagan Tools' config.");

        // Allagan Tools' JSON (its MinifyResolver) names ItemId "iid" and Quantity "qty"; the long names are written
        // too in case a version doesn't shorten them (unknown keys are ignored).
        var curated = new JsonArray(items.Select(i => (JsonNode)new JsonObject
        {
            ["iid"] = i.ItemId,
            ["qty"] = (uint)Math.Max(i.Held, 1),
            ["ItemId"] = i.ItemId,
            ["Quantity"] = (uint)Math.Max(i.Held, 1),
        }).ToArray());

        var list = filters.OfType<JsonObject>().FirstOrDefault(f =>
            (string?)f["Name"] == ListName && (int?)f["FilterType"] == CuratedListType);
        var result = "updated";
        if (list == null)
        {
            result = "added";
            static string Id() => Guid.NewGuid().ToString("N");
            var template = filters.OfType<JsonObject>().FirstOrDefault(f => (int?)f["FilterType"] == CuratedListType)
                           ?? filters.OfType<JsonObject>().FirstOrDefault(f => (int?)f["FilterType"] == 1);
            var columns = new JsonArray();
            string? nameColumn = null;
            if (template?["Columns"] is JsonArray cols)
                foreach (var c in cols.OfType<JsonObject>())
                {
                    var copy = JsonNode.Parse(c.ToJsonString())!.AsObject();
                    copy["Key"] = Id();
                    if ((string?)copy["ColumnName"] == "NameColumn")
                        nameColumn = (string?)copy["Key"];
                    columns.Add(copy);
                }
            list = new JsonObject
            {
                ["TableId"] = Id(),
                ["CraftTableId"] = Id(),
                ["Name"] = ListName,
                ["DisplayInTabs"] = true,
                ["FilterType"] = CuratedListType,
                ["Key"] = Id(),
                ["Order"] = filters.OfType<JsonObject>().Select(f => (int?)f["Order"] ?? 0).DefaultIfEmpty(0).Max() + 1,
                ["Columns"] = columns,
            };
            if (nameColumn != null)
            {
                list["DefaultSortColumn"] = nameColumn;
                list["DefaultSortOrder"] = 1;
            }
            filters.Add(list);
        }
        list["CuratedItems"] = curated;

        File.Copy(configPath, backupPath, overwrite: true);
        var tmp = configPath + ".levemammet.tmp";
        File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
        File.Move(tmp, configPath, overwrite: true);
        return result;
    }
}
