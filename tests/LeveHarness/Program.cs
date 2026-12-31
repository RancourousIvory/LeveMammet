using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using LeveMammet;
using Lumina;
using Lumina.Excel;

// Usage: LeveHarness [sqpack dir] [fixtures dir]
// Builds Leve Mammet's leve table from the installed game, checks it against FFXIVCollect's list
// (fixtures/leves_fc.json), then runs the phases with FFXIVCollect's "owned" leves as the done set.
// fixtures/ holds a frozen copy of market prices, vendor prices and leve lists (from 2026-12-10), so every check
// runs offline on the same data. The plugin prices leves with Scorer; scored.json is its output on the fixtures.
var sqpack = args.Length > 0 && !args[0].StartsWith("--") ? args[0] : @"C:\Program Files (x86)\SquareEnix\FINAL FANTASY XIV - A Realm Reborn\game\sqpack";
var planData = args.Length > 1 && !args[0].StartsWith("--") && !args[1].StartsWith("--") ? args[1]
    : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "fixtures"));
var scored = Path.Combine(AppContext.BaseDirectory, "scored.json");

if (args.Contains("--itemcats"))
{
    var items = new GameData(sqpack).GetExcelSheet<Lumina.Excel.Sheets.Item>()!;
    foreach (var id in args[Array.IndexOf(args, "--itemcats") + 1].Split(',').Select(uint.Parse))
    {
        var it = items.GetRow(id);
        Console.WriteLine($"{id}\t{it.ItemUICategory.RowId}\t{it.ItemUICategory.ValueNullable?.Name.ExtractText()}\t{it.Name.ExtractText()}");
    }
    return;
}
if (args.Contains("--subnames")) { SubProbe.ProbeNames(new GameData(sqpack), args[Array.IndexOf(args, "--subnames") + 1].Split('|')); return; }
if (args.Contains("--subprobe")) { SubProbe.Run(new GameData(sqpack)); return; }
if (args.Contains("--update-givers")) { Environment.ExitCode = GiversTool.Run(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\..\LeveMammet\givers.json")); return; }
if (args.Contains("--fetch-test"))
{
    // Live: the plugin's Universalis client on five items, Aether and Siren.
    var api = new Universalis();
    uint[] ids = [36047, 44093, 27957, 36114, 36060];
    foreach (var where in new[] { "Aether", "Siren" })
    {
        var (got, asked) = api.Fetch(where, ids, System.Threading.CancellationToken.None);
        foreach (var (k, v) in got)
            Console.WriteLine($"{where} {k}: minNQ {v.MinPriceNq} minHQ {v.MinPriceHq}, {v.Listings.Count} listings (cheapest HQ {Scorer.CheapestWorld(v, true) ?? "-"}), {v.RecentHistory.Count} sales, uploaded {DateTimeOffset.FromUnixTimeMilliseconds(v.LastUploadTime).ToLocalTime():MMM d HH:mm}");
        Console.WriteLine($"{where}: {got.Count} items, {asked.Count} asked");
    }
    Console.WriteLine($"requests {api.Requests}, 429s {api.Http429}, errors {api.Errors.Count}");
    return;
}
if (args.Contains("--worlds")) { Environment.ExitCode = WorldsCheck.Run(new GameData(sqpack)); return; }
if (args.Contains("--quests")) { QuestProbe.Run(new GameData(sqpack)); return; }
if (args.Contains("--npc")) { Probe2.Run(new GameData(sqpack), args.SkipWhile(a => a != "--npc").Skip(1).ToArray()); return; }
if (args.Contains("--probe")) { Probe.Run(new GameData(sqpack), args.SkipWhile(a => a != "--probe").Skip(1).Select(uint.Parse).ToArray()); return; }
var data = new LeveData(new LuminaSheets(new GameData(sqpack)), LeveGiver.Embedded());
{
    // The plugin's own pricing on the fixtures (game vendor prices, locked leves from game_done.json).
    var gd0 = new GameData(sqpack);
    var doneDoc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(planData, "game_done.json"))).RootElement.GetProperty("characters");
    var locked0 = doneDoc.EnumerateObject().First().Value.TryGetProperty("locked", out var lk0)
        ? lk0.EnumerateArray().Select(e => e.GetUInt32()).ToHashSet() : new HashSet<uint>();
    var doc0 = Scorer.Score(data, MarketStore.Load(planData), new VendorIndex(new LuminaSheets(gd0)).Prices(), locked0, "Primal", "Siren", DateTimeOffset.UtcNow);
    File.WriteAllText(scored, System.Text.Json.JsonSerializer.Serialize(doc0));
}
if (args.Contains("--allagan"))
{
    var gda = new GameData(sqpack);
    Environment.ExitCode = AllaganFilterCheck.Run(gda, data, new LuminaSheets(gda), planData,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher", "pluginConfigs"),
        args.SkipWhile(a => a != "--allagan").Skip(1).FirstOrDefault() ?? Path.Combine(Path.GetTempPath(), "levemammet-allagan"));
    return;
}
if (args.Contains("--craftlist"))
{
    Environment.ExitCode = AllaganCraftsCheck.Run(data, new RecipeData(new LuminaSheets(new GameData(sqpack))), scored);
    return;
}
if (args.Contains("--artisanlist"))
{
    Environment.ExitCode = ArtisanListsCheck.Run(data, new RecipeData(new LuminaSheets(new GameData(sqpack))), scored);
    return;
}
if (args.Contains("--usefirst"))
{
    using var made = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(planData, "game_done.json")));
    Environment.ExitCode = UseFirstCheck.Run(data, new LuminaSheets(new GameData(sqpack)), scored, made.RootElement.GetProperty("characters")
        .EnumerateObject().First().Value.GetProperty("done").EnumerateArray().Select(e => e.GetUInt32()).ToHashSet(),
        args.SkipWhile(a => a != "--usefirst").Skip(1).FirstOrDefault());
    return;
}
if (args.Contains("--rolls"))
{
    var gdo = new LuminaSheets(new GameData(sqpack));
    Environment.ExitCode = RollStockCheck.Run(data, new RecipeData(gdo), new VendorIndex(gdo).Prices(), planData);
    return;
}
if (args.Contains("--repeats"))
{
    using var made = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(planData, "game_done.json")));
    var gdr = new GameData(sqpack);
    Environment.ExitCode = RepeatCheck.Run(gdr, data, new LuminaSheets(gdr), planData, made.RootElement.GetProperty("characters")
        .EnumerateObject().First().Value.GetProperty("done").EnumerateArray().Select(e => e.GetUInt32()).ToHashSet());
    return;
}
if (args.Contains("--turnin"))
{
    // Needs a saved bag of your own; none is kept in git.
    var own = args.SkipWhile(a => a != "--turnin").Skip(1).FirstOrDefault();
    if (own == null || !File.Exists(own)) { Console.WriteLine("--turnin needs a saved bag file (see README)"); Environment.ExitCode = 1; return; }
    Environment.ExitCode = TurnInCheck.Run(new GameData(sqpack), data, new LuminaSheets(new GameData(sqpack)), scored,
        own, Path.Combine(planData, "game_done.json"));
    return;
}
if (args.Contains("--fetch-ingredients"))
{
    Environment.ExitCode = CraftCostCheck.Fetch(data, new RecipeData(new LuminaSheets(new GameData(sqpack))), planData);
    return;
}
if (args.Contains("--craft"))
{
    var gdc = new GameData(sqpack);
    var heldAt = MaterialCheck.ReadAllagan(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher", "pluginConfigs"));
    Environment.ExitCode = CraftCostCheck.Run(data, new RecipeData(new LuminaSheets(gdc)), new VendorIndex(new LuminaSheets(gdc)).Prices(), planData,
        heldAt.Held.ToDictionary(kv => kv.Key, kv => kv.Value.Bags + kv.Value.Saddle + kv.Value.Retainers));
    return;
}
if (args.Contains("--issuers")) { Probe3.Run(new GameData(sqpack), data, Path.Combine(planData, "leves_fc.json"), [1001794, 1001795, 1001796, 1004417]); return; }
if (args.Contains("--materials-compare"))
{
    var i = Array.IndexOf(args, "--materials-compare");
    MaterialCheck.Compare(args[i + 1], args[i + 2]);
    return;
}
if (args.Contains("--parity"))
{
    Environment.ExitCode = ParityCheck.Run(data, new LuminaSheets(new GameData(sqpack)), planData);
    return;
}
if (args.Contains("--vendors"))
{
    Environment.ExitCode = VendorCheck.Run(new LuminaSheets(new GameData(sqpack)), planData);
    return;
}
if (args.Contains("--prices"))
{
    Environment.ExitCode = PriceCheck.Run(scored, planData);
    return;
}

if (args.Contains("--materials"))
{
    MaterialCheck.Run(new GameData(sqpack), data, scored, Path.Combine(planData, "game_done.json"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher", "pluginConfigs"),
        Environment.GetEnvironmentVariable("TEAMCRAFT_DATA") ?? "", Environment.GetEnvironmentVariable("LEVE_SNAPSHOTS") ?? "");
    return;
}
Console.WriteLine($"Game: {data.Leves.Count} leves, {data.CombatClassJobs.Count} combat classes/jobs");
foreach (var g in data.Leves.GroupBy(l => (l.Kind, l.Large)).OrderBy(g => g.Key))
    Console.WriteLine($"  {g.Key.Kind,-8} {(g.Key.Large ? "(L)" : "   ")} {g.Count()}");

// 1) Same ids and kinds as FFXIVCollect (the plan's rows[].id)?
using var fcDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(planData, "leves_fc.json")));
var fc = fcDoc.RootElement.GetProperty("results").EnumerateArray().ToList();
int same = 0, missing = 0, nameDiff = 0, kindDiff = 0, locDiff = 0;
foreach (var r in fc)
{
    var id = r.GetProperty("id").GetUInt32();
    if (!data.ById.TryGetValue(id, out var l)) { missing++; if (missing <= 5) Console.WriteLine($"  not in game table: {id} {r.GetProperty("name")}"); continue; }
    same++;
    if (!string.Equals(l.Name, r.GetProperty("name").GetString(), StringComparison.OrdinalIgnoreCase)) { nameDiff++; if (nameDiff <= 3) Console.WriteLine($"  name differs {id}: '{l.Name}' vs '{r.GetProperty("name")}'"); }
    var craft = r.GetProperty("craft").GetString();
    var cat = r.GetProperty("category").GetString()!;
    var expect = craft switch
    {
        "Tradecraft" => LeveKind.Trade, "Fieldcraft" => LeveKind.Field,
        _ => cat == "General" ? LeveKind.Battle : LeveKind.Company,
    };
    var cls = l.ClassJobId != 0 ? data.ClassName(l.ClassJobId) : l.GrandCompany != 0 ? LeveData.GcNames[l.GrandCompany] : "General";
    if (expect != l.Kind || !cat.Contains(cls.Replace("Order of the ", ""), StringComparison.OrdinalIgnoreCase)) { kindDiff++; if (kindDiff <= 5) Console.WriteLine($"  kind differs {id} {l.Name}: {l.Kind}/{cls} vs {craft}/{cat}"); }
    var loc = r.GetProperty("location");
    if (float.TryParse(loc.GetProperty("x").GetString(), out var fx) && float.TryParse(loc.GetProperty("y").GetString(), out var fy)
        && (Math.Abs(fx - l.X) > 0.3 || Math.Abs(fy - l.Y) > 0.3)) { locDiff++; if (locDiff <= 3) Console.WriteLine($"  location differs {id} {l.Name}: {l.Place} ({l.X:0.0}, {l.Y:0.0}) vs {loc.GetProperty("name")} ({fx}, {fy})"); }
}
var extra = data.Leves.Where(l => !fc.Any(r => r.GetProperty("id").GetUInt32() == l.Id)).ToList();
Console.WriteLine($"FFXIVCollect {fc.Count}: {same} matched, {missing} missing, {nameDiff} name diffs, {kindDiff} kind diffs, {locDiff} levemete position diffs; {extra.Count} game leves not on FFXIVCollect");
Console.WriteLine("  extra ids: " + string.Join(", ", extra.Select(l => l.Id)));
foreach (var l in extra.Take(20)) Console.WriteLine($"  extra: {l.Id} {l.Name} {l.Kind} Lv {l.Level}");
Console.WriteLine();
Console.WriteLine($"Leve hubs: {data.Hubs.Count}");
foreach (var h in data.Hubs.OrderBy(h => h.Expansion).ThenBy(h => h.QuestId))
{
    var ls = data.Leves.Where(l => l.UnlockQuest == h.QuestId).ToList();
    Console.WriteLine($"  {h.Name,-34} {h.ExpansionName,-22} {h.Place} ({h.X:0.0}, {h.Y:0.0}) {h.Issuer}: {ls.Count} leves Lv {(ls.Count > 0 ? ls.Min(l => l.Level) : 0)}-{(ls.Count > 0 ? ls.Max(l => l.Level) : 0)} [{string.Join(", ", ls.GroupBy(l => l.Kind).Select(g => $"{g.Key} {g.Count()}"))}] needs {string.Join(" + ", h.Requires.Select(r => r.Name))}");
}
var ungated = data.Leves.Where(l => l.UnlockQuest == 0 && l.Kind != LeveKind.Company).ToList();
Console.WriteLine($"  no unlock quest: {ungated.Count} leves, places: {string.Join(", ", ungated.GroupBy(l => l.Place).Select(g => $"{g.Key} {g.Count()} (Lv {g.Min(l => l.Level)}-{g.Max(l => l.Level)})"))}");
var s = data.ById[501];
Console.WriteLine($"Sample: {s.Name} from {s.Levemete}, {s.Place} ({s.X:0.0}, {s.Y:0.0})");

// 2) Phases with FFXIVCollect's done set (battlecraft + company only) and every class at 100.
using var ownDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(planData, "c_leves_owned.json")));
var done = ownDoc.RootElement.EnumerateArray().Select(e => e.GetProperty("id").GetUInt32()).ToHashSet();
Console.WriteLine($"\nFFXIVCollect done set: {done.Count} leves");
var tuli = data.Hubs.First(h => h.Name == "Leves of Tuliyollal").QuestId;
foreach (var (label, lvl, dtLocked) in new[] { ("all classes 100", 100, false), ("crafters/gatherers 50", 50, false), ("all 100, Tuliyollal locked", 100, true) })
{
    var snap = new PlayerSnapshot { IsDone = done.Contains, ClassLevel = _ => lvl, CombatLevel = 100, GrandCompany = 1,
        IsUnlocked = id => !dtLocked || data.ById[id].UnlockQuest != tuli };
    var phases = Phases.Compute(data, snap);
    Console.WriteLine($"-- {label}");
    foreach (var ph in phases)
        Console.WriteLine($"  {ph.Number} {ph.Title,-58} left {ph.Remaining,5}  now {ph.DoableNow,4}  {ph.Focus} {ph.FocusDone}/{ph.FocusTotal}  {ph.Note}");
    var cur = Phases.Current(phases);
    Console.WriteLine($"  current: phase {cur.Number}");
    foreach (var g in Phases.Candidates(data, snap, cur).Take(3))
        Console.WriteLine($"    {g.Key}: {string.Join(", ", g.Take(4).Select(l => $"Lv{l.Level} {l.Name}"))}");
}

BatchCheck.Run(data, done, scored);
CraftCheck.Run(new GameData(sqpack), data, done, scored);

sealed class LuminaSheets(GameData gd) : ISheets
{
    public ExcelSheet<T> Sheet<T>() where T : struct, IExcelRow<T> => gd.GetExcelSheet<T>()!;
    public SubrowExcelSheet<T> Subrows<T>() where T : struct, IExcelSubrow<T> => gd.GetSubrowExcelSheet<T>()!;
}
