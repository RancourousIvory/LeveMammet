using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel;
using Lumina.Excel.Sheets;
#if !LEVE_HARNESS
using Dalamud.Plugin.Services;
#endif

namespace LeveMammet;

public enum LeveKind { Battle, Company, Trade, Field }

/// <summary>One leve from the game's Leve sheet.</summary>
public sealed record LeveInfo(
    uint Id, string Name, int Level, LeveKind Kind,
    uint ClassJobId,      // crafter / gatherer ClassJob row, 0 for battle and company leves
    int GrandCompany,     // 1 Maelstrom, 2 Twin Adder, 3 Immortal Flames; 0 otherwise
    bool Large, int Cost,
    string Levemete, string Place, uint Territory, uint Map, float X, float Y)
{
    public bool HasLocation => Map != 0;

    /// <summary>Tradecraft only (CraftLeve sheet): the turn-in item, how many per turn-in, and extra turn-ins allowed.</summary>
    public uint TurnInItem { get; init; }

    /// <summary>The "Leves of …" quest that opens this levemete, or 0 if none applies (see <see cref="LeveHub"/>).</summary>
    public uint UnlockQuest { get; init; }

    /// <summary>
    /// Who you hand the leve in to (the game's Leve.LevelLevemete, which for tradecraft and many fieldcraft leves is
    /// the client, not the levemete who gives the leve). Empty when it's the same NPC as <see cref="LeveInfo.Levemete"/>.
    /// </summary>
    public string TurnInNpc { get; init; } = "";
    public string TurnInPlace { get; init; } = "";

    /// <summary>False when the giver isn't in givers.json (e.g. a leve added by a newer patch) and Levemete is the hand-in NPC.</summary>
    public bool GiverKnown { get; init; } = true;
    public int TurnInQty { get; init; }

    /// <summary>Gil for one turn-in (the game's Leve.GilReward; HQ pays double).</summary>
    public int Gil { get; init; }
    public string TurnInName { get; init; } = "";

    /// <summary>XP for one NQ turn-in (the game's Leve.ExpReward; HQ pays double).</summary>
    public uint Exp { get; init; }

    /// <summary>Fieldcraft leves: the item to gather and hand in (from the leve list), or 0.</summary>
    public uint FieldItem { get; init; }
    public string FieldItemName { get; init; } = "";
    public int FieldItemQty { get; init; }
    public int Repeats { get; init; }
}

/// <summary>
/// Who gives a leve and where, and a fieldcraft leve's turn-in item, as FFXIVCollect's leve list has them. The game
/// data has no "giver" field, so this ships with the plugin as givers.json (regenerate with the harness's
/// --update-givers after a patch adds leves).
/// </summary>
public sealed record LeveGiver(string Name, string Place, float X, float Y, uint FieldItem = 0, int FieldQty = 0)
{
    public static Dictionary<uint, LeveGiver> Embedded()
    {
        using var s = typeof(LeveGiver).Assembly.GetManifestResourceStream("LeveMammet.givers.json")
                      ?? throw new InvalidOperationException("givers.json is missing from the plugin");
        return Parse(System.Text.Json.JsonDocument.Parse(s));
    }

    public static Dictionary<uint, LeveGiver> Parse(System.Text.Json.JsonDocument doc)
    {
        var map = new Dictionary<uint, LeveGiver>();
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            var a = p.Value;
            map[uint.Parse(p.Name)] = new LeveGiver(a[0].GetString() ?? "", a[1].GetString() ?? "", a[2].GetSingle(), a[3].GetSingle(),
                a.GetArrayLength() > 4 ? a[4].GetUInt32() : 0, a.GetArrayLength() > 5 ? a[5].GetInt32() : 0);
        }
        return map;
    }
}

/// <summary>Excel access, so the tables can be loaded by Dalamud or by a plain Lumina test harness.</summary>
public interface ISheets
{
    ExcelSheet<T> Sheet<T>() where T : struct, IExcelRow<T>;
    SubrowExcelSheet<T> Subrows<T>() where T : struct, IExcelSubrow<T>;
}

#if !LEVE_HARNESS
public sealed class DalamudSheets(IDataManager data) : ISheets
{
    public ExcelSheet<T> Sheet<T>() where T : struct, IExcelRow<T> => data.GetExcelSheet<T>();
    public SubrowExcelSheet<T> Subrows<T>() where T : struct, IExcelSubrow<T> => data.GetSubrowExcelSheet<T>();
}
#endif

/// <summary>
/// A "Leves of …" quest, which opens the levemetes in its area. Each needs story progress first
/// (its previous quests), which is how a character's patch limits the leves it can take.
/// </summary>
public sealed record LeveHub(uint QuestId, string Name, string Place, int Expansion, string ExpansionName,
    uint Territory, uint Map, float X, float Y, string Issuer, (uint Id, string Name)[] Requires);

/// <summary>Static leve tables read once from the game data.</summary>
public sealed class LeveData
{
    public const uint CRP = 8, BSM = 9, ARM = 10, GSM = 11, LTW = 12, WVR = 13, ALC = 14, CUL = 15, MIN = 16, BTN = 17, FSH = 18;

    /// <summary>Crafters in the plan's order: Culinarian and Alchemist first (they profit when buying items).</summary>
    public static readonly uint[] Crafters = [CUL, ALC, CRP, BSM, ARM, GSM, LTW, WVR];
    public static readonly uint[] Gatherers = [MIN, BTN, FSH];

    public static readonly string[] GcNames = ["", "Maelstrom", "Order of the Twin Adder", "Immortal Flames"];

    /// <summary>
    /// Rows left in the Leve sheet that no levemete offers (several still have Japanese placeholder names).
    /// Found by comparing the sheet with FFXIVCollect's list (tests/LeveHarness), 2026-11-21.
    /// </summary>
    private static readonly HashSet<uint> Unused =
        [502, 508, 514, 519, 525, 531, 542, 544, 552, 554, 562, 564, 582, 597, 822, 827, 832];

    /// <summary>Starting-city territories: Limsa Upper Decks, Ul'dah Steps of Nald, New Gridania. Their quests
    /// are the very first leve quests, issued in the city but covering the camps outside, so they gate nothing here.</summary>
    private static readonly HashSet<uint> StartCities = [128, 130, 132];

    public List<LeveHub> Hubs { get; } = new();
    public List<LeveInfo> Leves { get; } = new();
    public Dictionary<uint, LeveInfo> ById { get; } = new();
    public Dictionary<uint, string> ClassNames { get; } = new();

    /// <summary>ClassJob row → index into PlayerState.ClassJobLevels (−1 if none).</summary>
    public Dictionary<uint, int> ExpArrayIndex { get; } = new();

    /// <summary>ClassJob rows for combat classes and jobs (battle and company leves accept any of them).</summary>
    public List<uint> CombatClassJobs { get; } = new();

    /// <summary>Leves whose giver came from the leve list, and those where it couldn't be placed in the game.</summary>
    public int GiversApplied { get; }
    public List<string> GiverProblems { get; } = new();

    /// <param name="givers">
    /// Leve id → who gives the leve and where (FFXIVCollect's issuer, shipped as givers.json). The game data
    /// has no "giver" field: Leve.LevelLevemete is where you hand the leve in. Without this, leves show the hand-in NPC.
    /// </param>
    public LeveData(ISheets sheets, IReadOnlyDictionary<uint, LeveGiver>? givers = null)
    {
        foreach (var cj in sheets.Sheet<ClassJob>())
        {
            if (cj.RowId == 0) continue;
            ExpArrayIndex[cj.RowId] = cj.ExpArrayIndex;
            ClassNames[cj.RowId] = Title(cj.Name.ExtractText());
            if (cj.ExpArrayIndex >= 0 && (cj.RowId < CRP || cj.RowId > FSH))
                CombatClassJobs.Add(cj.RowId);
        }

        var npcs = sheets.Sheet<ENpcResident>();
        var craftLeves = sheets.Sheet<CraftLeve>();
        var items = sheets.Sheet<Item>();
        var quests = sheets.Sheet<Quest>();
        foreach (var q in quests)
        {
            var qname = q.Name.ExtractText();
            if (!qname.StartsWith("Leves of ") || q.IssuerLocation.ValueNullable is not { } ql || ql.Map.ValueNullable is not { } qm)
                continue;
            if (StartCities.Contains(ql.Territory.RowId))
                continue;
            var requires = q.PreviousQuest.Where(r => r.RowId != 0)
                .Select(r => (r.RowId, quests.TryGetRow(r.RowId, out var pq) ? pq.Name.ExtractText() : $"Quest {r.RowId}"))
                .ToArray();
            Hubs.Add(new LeveHub(q.RowId, qname, qm.PlaceName.ValueNullable?.Name.ExtractText() ?? "", (int)q.Expansion.RowId,
                q.Expansion.ValueNullable?.Name.ExtractText() ?? "", ql.Territory.RowId, qm.RowId,
                ToMapCoord(ql.X, qm.OffsetX, qm.SizeFactor), ToMapCoord(ql.Z, qm.OffsetY, qm.SizeFactor),
                npcs.TryGetRow(q.IssuerStart.RowId, out var issuer) ? Title(issuer.Singular.ExtractText()) : "", requires));
        }
        foreach (var l in sheets.Sheet<Leve>())
        {
            var name = l.Name.ExtractText();
            if (string.IsNullOrWhiteSpace(name) || Unused.Contains(l.RowId)) continue;

            var type = l.LeveAssignmentType.RowId;
            LeveKind kind;
            uint classJob = 0;
            var gc = 0;
            switch (type)
            {
                case 1: kind = LeveKind.Battle; break;
                case 2: kind = LeveKind.Field; classJob = MIN; break;
                case 3: kind = LeveKind.Field; classJob = BTN; break;
                case 4: kind = LeveKind.Field; classJob = FSH; break;
                case >= 5 and <= 12: kind = LeveKind.Trade; classJob = CRP + (type - 5); break;
                case >= 13 and <= 15: kind = LeveKind.Company; gc = (int)type - 12; break;
                default: continue; // retired leve systems (faction leves etc.)
            }

            string levemete = "", place = "";
            uint territory = 0, map = 0;
            float x = 0, y = 0;
            if (l.LevelLevemete.ValueNullable is { } lvl)
            {
                if (npcs.TryGetRow(lvl.Object.RowId, out var npc))
                    levemete = Title(npc.Singular.ExtractText());
                territory = lvl.Territory.RowId;
                if (lvl.Map.ValueNullable is { } m)
                {
                    map = m.RowId;
                    place = m.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
                    x = ToMapCoord(lvl.X, m.OffsetX, m.SizeFactor);
                    y = ToMapCoord(lvl.Z, m.OffsetY, m.SizeFactor);
                }
            }

            uint turnIn = 0;
            int turnInQty = 0, repeats = 0;
            if (kind == LeveKind.Trade && craftLeves.TryGetRow(l.DataId.RowId, out var cl) && cl.Item.Count > 0)
            {
                turnIn = cl.Item[0].RowId;
                // (L) leves list the item in three slots (1 each): the turn-in is all of them.
                for (var i = 0; i < cl.Item.Count; i++)
                    if (cl.Item[i].RowId == turnIn)
                        turnInQty += cl.ItemCount[i];
                repeats = cl.Repeats;
            }

            // The giver, placed where that NPC stands in the game (nearest the listed coordinates in that zone).
            string turnInNpc = "", turnInPlace = "";
            var giverKnown = false;
            if (givers != null && givers.TryGetValue(l.RowId, out var g))
            {
                giverKnown = true;
                if (!string.Equals(g.Name, levemete, StringComparison.OrdinalIgnoreCase))
                {
                    var spot = NpcSpots(sheets, g.Name)
                        .Where(s => s.Place == g.Place)
                        .MinBy(s => (s.X - g.X) * (s.X - g.X) + (s.Y - g.Y) * (s.Y - g.Y));
                    if (spot != null && Math.Abs(spot.X - g.X) < 1.5 && Math.Abs(spot.Y - g.Y) < 1.5)
                    {
                        (turnInNpc, turnInPlace) = (levemete, place);
                        (levemete, place, territory, map, x, y) = (spot.Name, spot.Place, spot.Territory, spot.Map, spot.X, spot.Y);
                        GiversApplied++;
                    }
                    else
                        GiverProblems.Add($"{l.RowId} {name}: {g.Name} ({g.Place} {g.X:0.0}, {g.Y:0.0}) not found in the game's NPC positions" +
                                          (spot != null ? $"; nearest {spot.Place} ({spot.X:0.0}, {spot.Y:0.0})" : ""));
                }
            }

            // The unlock quest issued nearest this levemete in the same area. Company leves follow
            // Grand Company rank instead, so they have none.
            var hub = kind == LeveKind.Company ? null : Hubs.Where(h => h.Territory == territory)
                .MinBy(h => (h.X - x) * (h.X - x) + (h.Y - y) * (h.Y - y));

            var info = new LeveInfo(l.RowId, name, l.ClassJobLevel, kind, classJob, gc,
                l.AllowanceCost >= 10, l.AllowanceCost, levemete, place, territory, map, x, y)
            {
                TurnInNpc = turnInNpc, TurnInPlace = turnInPlace, GiverKnown = giverKnown,
                FieldItem = kind == LeveKind.Field && givers != null && givers.TryGetValue(l.RowId, out var fg) ? fg.FieldItem : 0,
                FieldItemQty = kind == LeveKind.Field && givers != null && givers.TryGetValue(l.RowId, out var fq) ? fq.FieldQty : 0,
                FieldItemName = kind == LeveKind.Field && givers != null && givers.TryGetValue(l.RowId, out var fn) && fn.FieldItem != 0
                                && items.TryGetRow(fn.FieldItem, out var fi) ? fi.Name.ExtractText() : "",
                Gil = (int)l.GilReward, Exp = l.ExpReward, TurnInName = turnIn != 0 && items.TryGetRow(turnIn, out var ti) ? ti.Name.ExtractText() : "",
                TurnInItem = turnIn, TurnInQty = turnInQty, Repeats = repeats, UnlockQuest = hub?.QuestId ?? 0,
            };
            Leves.Add(info);
            ById[info.Id] = info;
        }
    }

    private Dictionary<string, List<NpcSpot>>? spots;

    /// <summary>Every place an NPC of this name stands (Level rows of type 8), with map coordinates.</summary>
    private List<NpcSpot> NpcSpots(ISheets sheets, string name)
    {
        if (spots == null)
        {
            spots = new Dictionary<string, List<NpcSpot>>(StringComparer.OrdinalIgnoreCase);
            var npcs = sheets.Sheet<ENpcResident>();
            foreach (var lv in sheets.Sheet<Level>())
            {
                if (lv.Type != 8 || lv.Map.ValueNullable is not { } m || !npcs.TryGetRow(lv.Object.RowId, out var npc))
                    continue;
                var n = Title(npc.Singular.ExtractText());
                if (n.Length == 0) continue;
                if (!spots.TryGetValue(n, out var list))
                    spots[n] = list = new List<NpcSpot>();
                list.Add(new NpcSpot(n, m.PlaceName.ValueNullable?.Name.ExtractText() ?? "", lv.Territory.RowId, m.RowId,
                    ToMapCoord(lv.X, m.OffsetX, m.SizeFactor), ToMapCoord(lv.Z, m.OffsetY, m.SizeFactor)));
            }
        }
        return spots.TryGetValue(name, out var s) ? s : [];
    }

    private sealed record NpcSpot(string Name, string Place, uint Territory, uint Map, float X, float Y);

    public LeveHub? Hub(uint questId) => Hubs.FirstOrDefault(h => h.QuestId == questId);

    public string ClassName(uint classJob) => ClassNames.TryGetValue(classJob, out var n) ? n : $"Class {classJob}";

    private static readonly string[] Abbrs = ["CRP", "BSM", "ARM", "GSM", "LTW", "WVR", "ALC", "CUL", "MIN", "BTN", "FSH"];

    /// <summary>The game's three-letter abbreviation for a crafter or gatherer (CUL, WVR …).</summary>
    public static string Abbr(uint classJob) => classJob is >= CRP and <= FSH ? Abbrs[classJob - CRP] : "?";

    /// <summary>World position → in-game map coordinate (the numbers the map shows, 1.0–42.0).</summary>
    public static float ToMapCoord(float raw, short offset, ushort sizeFactor) =>
        // Dalamud's MapUtil is the game's own conversion (found in the client); the older 41/c formula this replaced
        // differed by up to 0.045 and showed a different tenth on 17% of coordinates (arch review 2026-12-12).
        Dalamud.Utility.MapUtil.ConvertWorldCoordXZToMapCoord(raw, sizeFactor, offset);

    private static string Title(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
