using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using LeveMammet;
using Lumina;
using Lumina.Excel.Sheets;

/// <summary>
/// The material order and the where-used index, run on real data outside the game:
/// - done leves from leve-plan's game_done.json (written by Leve Mammet in game),
/// - what the character holds from Allagan Tools' own save file (inventories.csv: bags, saddlebag, retainers),
/// then three checks that don't rely on the index's own code:
/// (a) brute force: every recipe of every crafter, straight from the sheets, for every unfinished leve;
/// (b) Teamcraft's own recipe and leve data (from the installed Teamcraft app) for a sample of leves;
/// (c) a dated inventory snapshot of leve materials, to compare after a week (--materials-compare).
/// </summary>
static class MaterialCheck
{
    static readonly string CharKey = Environment.GetEnvironmentVariable("LEVE_CHARACTER") ?? "Your Name@World";
    static readonly string Character = CharKey.Split('@')[0];

    public sealed record Held(int Bags, int Saddle, int Retainers, int BagStacks, int SaddleStacks, int RetainerStacks)
    {
        public int Total => Bags + Saddle + Retainers;
        public int Stacks => BagStacks + SaddleStacks + RetainerStacks;
    }

    public static void Run(GameData gd, LeveData data, string planPath, string gameDone, string atDir, string tcDir, string snapDir)
    {
        var recipes = new RecipeData(new Sheets(gd));
        var plan = new PlanFile();
        plan.Refresh(planPath, DateTime.UtcNow, force: true);
        var done = ReadDone(gameDone);
        var (held, heldAt) = ReadAllagan(atDir);
        Console.WriteLine($"Done (game_done.json, {CharKey}): {done.Count} leves. Allagan Tools inventories.csv saved {heldAt:yyyy-MM-dd HH:mm}: {held.Count} different items held");

        int TurnIns(LeveInfo l) => 1 + (plan[l.Id]?.ExtraTurnIns ?? 0);
        var trade = data.Leves.Where(l => l.Kind == LeveKind.Trade && l.TurnInItem != 0).ToList();
        var idx = MaterialIndex.Build(recipes, trade, l => !done.Contains(l.Id), TurnIns, _ => 100);
        var idxNormal = MaterialIndex.Build(recipes, trade.Where(l => !l.Large), l => !done.Contains(l.Id), TurnIns, _ => 100);
        Console.WriteLine($"Index: {idx.ByLeve.Count} unfinished tradecraft leves ({idx.ByLeve.Keys.Count(id => data.ById[id].Large)} (L)), " +
                          $"{idx.Users.Count} items still needed, {idx.DoneUsers.Keys.Count(k => !idx.StillNeeded(k))} retired");
        int HeldOf(uint item) => held.TryGetValue(item, out var h) ? h.Total : 0;
        var heldMaterials = held.Keys.Where(idx.Knows).ToList();
        Console.WriteLine($"You hold {heldMaterials.Count} different leve materials ({heldMaterials.Sum(i => held[i].Stacks)} stacks): " +
                          $"{heldMaterials.Count(idx.StillNeeded)} still needed, {heldMaterials.Count(i => !idx.StillNeeded(i))} retired already" +
                          $" | counting only normal leves: {heldMaterials.Count(i => !idxNormal.StillNeeded(i))} retired");

        // ---- the two orders -------------------------------------------------------------------------------
        var normal = trade.Where(l => !l.Large && !done.Contains(l.Id)).ToList();
        var lvlOrder = CraftPlanner.LevelOrder(normal, plan).ToList();
        var orders = new List<(string Name, List<LeveInfo> Order, List<RetireStep>? Steps)> { ("level order (today)", lvlOrder, null) };
        foreach (var rule in Enum.GetValues<RetireRule>())
        {
            var st = MaterialOrder.Build(idx, normal, HeldOf, l => plan[l.Id]?.NetPerAllowance, rule);
            orders.Add((rule.ToString(), MaterialOrder.Flatten(st), st));
        }
        foreach (var (name, order, _) in orders)
            if (order.Count != normal.Count || order.Select(l => l.Id).Distinct().Count() != normal.Count)
                Console.WriteLine($"   BAD: {name} drops or repeats leves ({order.Count} of {normal.Count})");

        Console.WriteLine($"\n{normal.Count} unfinished normal tradecraft leves. Held leve materials retired after the first k leves, " +
                          "gross gil per allowance, and average leve level (all unfinished leves, (L) included, count as still to do):");
        foreach (var k in new[] { 35, 100, 200, 400 })
        {
            Console.WriteLine($"  first {k}:");
            foreach (var (name, order, _) in orders)
            {
                var (items, stacks) = RetiredAfter(idx, order.Take(k), held);
                var (gil, _) = CraftPlanner.CompareGil(order, order, k, plan);
                Console.WriteLine($"    {name,-20} {items,3} materials / {stacks,3} stacks retired; {gil,6:0} gil per allowance; avg Lv {order.Take(k).Average(l => l.Level),4:0.0}");
            }
        }
        var best = orders[1];
        Console.WriteLine($"\n{best.Name}: first steps");
        foreach (var s in best.Steps!.Take(10))
            Console.WriteLine($"   retire {recipes.Name(s.Material)} (hold {HeldOf(s.Material)}) at Lv {s.RetireLevel}: " +
                              string.Join(", ", s.Leves.Select(l => $"{Abbr(data, l)} {l.Level} {l.Name}")));
        var blockedByL = heldMaterials.Count(i => idx.StillNeeded(i) && idx.Users[i].All(u => u.Leve.Large));
        Console.WriteLine($"Held materials only (L) leves still use: {blockedByL}; held and used by both normal and (L) leves: " +
                          $"{heldMaterials.Count(i => idx.StillNeeded(i) && idx.Users[i].Any(u => u.Leve.Large) && idx.Users[i].Any(u => !u.Leve.Large))}");

        BruteForce(gd, data, recipes, idx, done);
        Teamcraft(tcDir, data, recipes, idx, done, normal);
        Snapshot(snapDir, data, recipes, idx, held, heldAt, done);
    }

    static string Abbr(LeveData data, LeveInfo l) => data.ClassName(l.ClassJobId) is { Length: >= 3 } n ? n[..3].ToUpperInvariant() : "?";

    /// <summary>Held materials (and their stacks) with no unfinished leve left after doing these leves.</summary>
    static (int Items, int Stacks) RetiredAfter(MaterialIndex idx, IEnumerable<LeveInfo> doing, Dictionary<uint, Held> held)
    {
        var doneNow = doing.Select(l => l.Id).ToHashSet();
        int items = 0, stacks = 0;
        foreach (var (item, h) in held)
            if (idx.Users.TryGetValue(item, out var users) && users.All(u => doneNow.Contains(u.Leve.Id)))
            {
                items++;
                stacks += h.Stacks;
            }
        return (items, stacks);
    }

    // ---- (a) brute force ------------------------------------------------------------------------------------
    /// <summary>
    /// Straight from the sheets, without RecipeData or the index: each unfinished tradecraft leve's turn-ins (every
    /// CraftLeve item slot), then every recipe any crafter has for each item, all the way down. That's a superset of
    /// the index's tree, so no item the index calls retired may appear in it.
    /// </summary>
    static void BruteForce(GameData gd, LeveData data, RecipeData recipes, MaterialIndex idx, HashSet<uint> done)
    {
        var leveSheet = gd.GetExcelSheet<Leve>()!;
        var craftLeve = gd.GetExcelSheet<CraftLeve>()!;
        var byResult = new Dictionary<uint, List<Recipe>>();
        foreach (var r in gd.GetExcelSheet<Recipe>()!)
            if (r.ItemResult.RowId != 0)
            {
                if (!byResult.TryGetValue(r.ItemResult.RowId, out var l)) byResult[r.ItemResult.RowId] = l = new();
                l.Add(r);
            }

        var all = new HashSet<uint>();
        var leves = 0;
        int slotDiffs = 0, normalDiffs = 0;
        foreach (var lv in leveSheet)
        {
            var type = lv.LeveAssignmentType.RowId;
            if (type is < 5 or > 12 || !data.ById.ContainsKey(lv.RowId) || done.Contains(lv.RowId))
                continue;
            if (!craftLeve.TryGetRow(lv.DataId.RowId, out var cl))
                continue;
            leves++;
            var slots = new Dictionary<uint, int>();
            for (var i = 0; i < cl.Item.Count; i++)
                if (cl.Item[i].RowId != 0 && cl.ItemCount[i] > 0)
                    slots[cl.Item[i].RowId] = slots.GetValueOrDefault(cl.Item[i].RowId) + cl.ItemCount[i];
            var info = data.ById[lv.RowId];
            if (slots.Count != 1 || !slots.TryGetValue(info.TurnInItem, out var n) || n != info.TurnInQty)
            {
                slotDiffs++;
                if (!info.Large) normalDiffs++;
                if (slotDiffs <= 4)
                    Console.WriteLine($"   (a) turn-in differs: {info.Name}{(info.Large ? "" : " (normal)")}: CraftLeve slots " +
                                      $"{string.Join(" + ", slots.Select(s => $"{s.Value}× {recipes.Name(s.Key)}"))}; Leve Mammet reads {info.TurnInQty}× {recipes.Name(info.TurnInItem)}");
            }
            var stack = new Stack<(uint, int)>(slots.Keys.Select(k => (k, 0)));
            var seen = new HashSet<uint>();
            while (stack.Count > 0)
            {
                var (item, depth) = stack.Pop();
                if (item is >= 2 and <= 19 || depth > 14 || !seen.Add(item))
                    continue;
                all.Add(item);
                if (byResult.TryGetValue(item, out var rs))
                    foreach (var r in rs)
                        for (var i = 0; i < r.Ingredient.Count; i++)
                            if (r.Ingredient[i].RowId != 0 && r.AmountIngredient[i] > 0)
                                stack.Push((r.Ingredient[i].RowId, depth + 1));
            }
        }
        var retired = idx.DoneUsers.Keys.Where(k => !idx.StillNeeded(k)).ToList();
        var wrong = retired.Where(all.Contains).ToList();
        var missingFromSuperset = idx.Users.Keys.Where(k => !all.Contains(k)).ToList();
        Console.WriteLine($"\n(a) Brute force: {leves} unfinished tradecraft leves, {all.Count} items in any recipe tree of theirs (every crafter's recipes).");
        Console.WriteLine($"    {retired.Count} items the index calls retired; in the brute-force trees anyway: {wrong.Count}" +
                          (wrong.Count > 0 ? " -> " + string.Join(", ", wrong.Take(12).Select(recipes.Name)) : "") +
                          $". Index items missing from the brute-force set: {missingFromSuperset.Count}. Turn-in differences: {slotDiffs} ({normalDiffs} on normal leves).");
    }

    // ---- (b) Teamcraft --------------------------------------------------------------------------------------
    /// <summary>
    /// Teamcraft's own data (leves.json, recipes.json from the installed app): turn-in items and the raw materials of
    /// a sample of leves, expanded with the same recipe choice (leve's own crafter for the turn-in, then the
    /// lowest-level non-expert recipe), compared with the index's raw materials.
    /// </summary>
    static void Teamcraft(string tcDir, LeveData data, RecipeData recipes, MaterialIndex idx, HashSet<uint> done, List<LeveInfo> normal)
    {
        string? F(string prefix) => Directory.Exists(tcDir) ? Directory.GetFiles(tcDir, prefix + "*.json").FirstOrDefault() : null;
        var (lf, rf) = (F("leves."), F("recipes."));
        if (lf == null || rf == null)
        {
            Console.WriteLine($"\n(b) Teamcraft data not found in {tcDir}: skipped");
            return;
        }
        using var lj = JsonDocument.Parse(File.ReadAllText(lf));
        using var rj = JsonDocument.Parse(File.ReadAllText(rf));
        var tcRecipes = new Dictionary<uint, List<(int Job, int Lvl, int Yield, bool Expert, (uint, int)[] Ing)>>();
        foreach (var r in rj.RootElement.EnumerateArray())
        {
            var res = U(r.GetProperty("result"));
            var ing = r.GetProperty("ingredients").EnumerateArray()
                .Select(i => (U(i.GetProperty("id")), (int)U(i.GetProperty("amount")))).ToArray();
            if (!tcRecipes.TryGetValue(res, out var l)) tcRecipes[res] = l = new();
            l.Add((r.GetProperty("job").GetInt32(), r.GetProperty("lvl").GetInt32(), Math.Max(1, r.GetProperty("yields").GetInt32()),
                r.TryGetProperty("expert", out var ex) && ex.GetBoolean(), ing));
        }

        Dictionary<uint, int> TcRaw(uint item, int count, int job)
        {
            var raw = new Dictionary<uint, int>();
            void Add(uint it, int n, bool top, int depth)
            {
                if (n <= 0 || it is >= 2 and <= 19 || depth > 12) return;
                if (!tcRecipes.TryGetValue(it, out var rs)) { raw[it] = raw.GetValueOrDefault(it) + n; return; }
                var r = top ? rs.FirstOrDefault(x => x.Job == job) : default;
                if (r.Ing == null)
                    r = rs.Where(x => !x.Expert).OrderBy(x => x.Lvl).ThenBy(x => x.Job).DefaultIfEmpty(rs[0]).First();
                var crafts = (n + r.Yield - 1) / r.Yield;
                foreach (var (i, a) in r.Ing) Add(i, a * crafts, false, depth + 1);
            }
            Add(item, count, true, 0);
            return raw;
        }

        // Every 12th unfinished normal leve, plus (L) leves with more than one turn-in slot in Teamcraft's data.
        var sample = normal.Where((_, i) => i % 12 == 0).ToList();
        var leves = lj.RootElement;
        sample.AddRange(data.Leves.Where(l => l.Kind == LeveKind.Trade && l.Large && !done.Contains(l.Id)).Take(6));
        int turnInSame = 0, rawSame = 0;
        var notes = new List<string>();
        foreach (var l in sample)
        {
            if (!leves.TryGetProperty(l.Id.ToString(CultureInfo.InvariantCulture), out var tl))
            {
                notes.Add($"{l.Name}: not in Teamcraft's leves");
                continue;
            }
            var tcItems = tl.GetProperty("items").EnumerateArray()
                .GroupBy(i => U(i.GetProperty("itemId"))).ToDictionary(g => g.Key, g => g.Sum(i => (int)U(i.GetProperty("amount"))));
            var job = tl.GetProperty("job").GetProperty("id").GetInt32();
            var oursQty = l.TurnInQty;
            if (tcItems.Count == 1 && tcItems.TryGetValue(l.TurnInItem, out var tq) && tq == oursQty)
                turnInSame++;
            else
                notes.Add($"{l.Name}: turn-in Teamcraft {string.Join(" + ", tcItems.Select(t => $"{t.Value}× {recipes.Name(t.Key)}"))} vs Leve Mammet {oursQty}× {recipes.Name(l.TurnInItem)}");

            // Raw materials for one turn-in of Teamcraft's turn-in amount, both sides.
            var tcQty = tcItems.GetValueOrDefault(l.TurnInItem, oursQty);
            var tcRaw = TcRaw(l.TurnInItem, tcQty, job);
            var ours = MaterialIndex.Expand(recipes, l with { TurnInQty = tcQty }, 1, _ => 100)
                .Where(kv => !recipes.ByItem.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            if (tcRaw.Count == ours.Count && tcRaw.All(kv => ours.GetValueOrDefault(kv.Key) == kv.Value))
                rawSame++;
            else
                notes.Add($"{l.Name}: raw materials differ: Teamcraft {Fmt(tcRaw, recipes)} | Leve Mammet {Fmt(ours, recipes)}");
        }
        Console.WriteLine($"\n(b) Teamcraft (installed app's data): {sample.Count} leves; turn-in item and amount the same for {turnInSame}, raw materials the same for {rawSame}");
        foreach (var n in notes.Take(10))
            Console.WriteLine("    " + n);
    }

    /// <summary>Teamcraft's numbers can be strings or floats; anything unreadable is 0.</summary>
    static uint U(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number when e.TryGetDouble(out var d) && d >= 0 => (uint)d,
        JsonValueKind.String when uint.TryParse(e.GetString(), out var u) => u,
        _ => 0,
    };

    static string Fmt(Dictionary<uint, int> d, RecipeData r) => string.Join(", ", d.OrderBy(kv => kv.Key).Select(kv => $"{kv.Value}× {r.Name(kv.Key)}"));

    // ---- (c) snapshot ---------------------------------------------------------------------------------------
    static void Snapshot(string dir, LeveData data, RecipeData recipes, MaterialIndex idx, Dictionary<uint, Held> held, DateTime heldAt, HashSet<uint> done)
    {
        if (dir.Length == 0)
            return;
        Directory.CreateDirectory(dir);
        var items = held.Where(kv => idx.Knows(kv.Key)).OrderBy(kv => recipes.Name(kv.Key)).Select(kv =>
        {
            var users = idx.Users.GetValueOrDefault(kv.Key) ?? new();
            return new
            {
                id = kv.Key, name = recipes.Name(kv.Key), held = kv.Value.Total, bags = kv.Value.Bags, saddlebag = kv.Value.Saddle,
                retainers = kv.Value.Retainers, stacks = kv.Value.Stacks, stillNeeded = users.Count > 0, leves = users.Count,
                needed = users.Sum(u => u.Amount), lowestLeve = users.Count > 0 ? $"{Abbr(data, users[0].Leve)} Lv {users[0].Leve.Level} {users[0].Leve.Name}" : "",
            };
        }).ToList();
        var day = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var doc = new
        {
            at = DateTime.Now.ToString("s", CultureInfo.InvariantCulture), inventorySavedAt = heldAt.ToString("s", CultureInfo.InvariantCulture),
            character = CharKey, leveDone = done.Count, materialsHeld = items.Count, stacksHeld = items.Sum(i => i.stacks),
            stillNeeded = items.Count(i => i.stillNeeded), stillNeededStacks = items.Where(i => i.stillNeeded).Sum(i => i.stacks),
            retired = items.Count(i => !i.stillNeeded), retiredStacks = items.Where(i => !i.stillNeeded).Sum(i => i.stacks),
            items,
        };
        var path = Path.Combine(dir, $"leve-materials-{day}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"\n(c) Snapshot {path}: {doc.materialsHeld} leve materials held in {doc.stacksHeld} stacks; " +
                          $"{doc.stillNeeded} still needed ({doc.stillNeededStacks} stacks), {doc.retired} retired ({doc.retiredStacks} stacks)");
    }

    /// <summary>Prints what changed between two snapshots (--materials-compare old.json new.json).</summary>
    public static void Compare(string oldPath, string newPath)
    {
        using var a = JsonDocument.Parse(File.ReadAllText(oldPath));
        using var b = JsonDocument.Parse(File.ReadAllText(newPath));
        string[] keys = ["leveDone", "materialsHeld", "stacksHeld", "stillNeeded", "stillNeededStacks", "retired", "retiredStacks"];
        Console.WriteLine($"{a.RootElement.GetProperty("at")} -> {b.RootElement.GetProperty("at")}");
        foreach (var k in keys)
        {
            var x = a.RootElement.GetProperty(k).GetInt32();
            var y = b.RootElement.GetProperty(k).GetInt32();
            Console.WriteLine($"  {k,-18} {x,5} -> {y,5} ({y - x:+0;-0;0})");
        }
        var before = a.RootElement.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("id").GetUInt32(), i => i.GetProperty("name").GetString());
        var after = b.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetUInt32()).ToHashSet();
        var gone = before.Where(kv => !after.Contains(kv.Key)).Select(kv => kv.Value).ToList();
        Console.WriteLine($"  no longer held: {gone.Count}{(gone.Count > 0 ? " (" + string.Join(", ", gone.Take(20)) + ")" : "")}");
    }

    // ---- inputs ---------------------------------------------------------------------------------------------
    public static HashSet<uint> ReadDone(string path)
    {
        using var d = JsonDocument.Parse(File.ReadAllText(path));
        return d.RootElement.GetProperty("characters").GetProperty(CharKey).GetProperty("done").EnumerateArray()
            .Select(e => e.GetUInt32()).ToHashSet();
    }

    /// <summary>
    /// Allagan Tools' saved inventories (inventories.csv, one row per filled slot): column 2 item, 3 quantity,
    /// 21 Allagan Tools' InventoryCategory (1 bags, 2 saddlebag, 3 premium saddlebag, 4 retainer bags), 23 owner id.
    /// Owner ids come from InventoryTools.json's SavedCharacters (the character, and retainers whose OwnerId is it).
    /// </summary>
    public static (Dictionary<uint, Held> Held, DateTime SavedAt) ReadAllagan(string atDir)
    {
        var csvPath = Path.Combine(atDir, "InventoryTools", "inventories.csv");
        using var cfg = JsonDocument.Parse(File.ReadAllText(Path.Combine(atDir, "InventoryTools.json")));
        var chars = cfg.RootElement.GetProperty("SavedCharacters");
        var me = chars.EnumerateObject().First(c => c.Value.GetProperty("Name").GetString() == Character && !c.Value.TryGetProperty("OwnerId", out _)).Name;
        var retainers = chars.EnumerateObject()
            .Where(c => c.Value.TryGetProperty("OwnerId", out var o) && o.ValueKind == JsonValueKind.Number && o.GetUInt64().ToString(CultureInfo.InvariantCulture) == me)
            .Select(c => c.Name).ToHashSet();
        var acc = new Dictionary<uint, int[]>();
        foreach (var line in File.ReadLines(csvPath))
        {
            var f = line.Split(',');
            if (f.Length < 24 || !uint.TryParse(f[2], out var item) || item == 0 || !int.TryParse(f[3], out var qty))
                continue;
            var cat = f[21];
            var owner = f[23];
            int slot = owner == me ? cat switch { "1" or "13" => 0, "2" or "3" => 1, _ => -1 } : retainers.Contains(owner) && cat == "4" ? 2 : -1;
            if (slot < 0)
                continue;
            item %= 500_000; // HQ ids, if any, count as the item
            if (!acc.TryGetValue(item, out var a)) acc[item] = a = new int[6];
            a[slot] += qty;
            a[3 + slot]++;
        }
        return (acc.ToDictionary(kv => kv.Key, kv => new Held(kv.Value[0], kv.Value[1], kv.Value[2], kv.Value[3], kv.Value[4], kv.Value[5])),
            File.GetLastWriteTime(csvPath));
    }

    sealed class Sheets(GameData gd) : ISheets
    {
        public Lumina.Excel.ExcelSheet<T> Sheet<T>() where T : struct, Lumina.Excel.IExcelRow<T> => gd.GetExcelSheet<T>()!;
        public Lumina.Excel.SubrowExcelSheet<T> Subrows<T>() where T : struct, Lumina.Excel.IExcelSubrow<T> => gd.GetSubrowExcelSheet<T>()!;
    }
}
