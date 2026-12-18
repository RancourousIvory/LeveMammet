using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Lumina;
using Lumina.Excel.Sheets;
static class Probe3
{
    // Where each NPC stands (Level rows), and how often the game's LevelLevemete NPC disagrees with FFXIVCollect's issuer.
    public static void Run(GameData gd, LeveMammet.LeveData data, string fcPath, uint[] npcIds)
    {
        var old = new LeveMammet.LeveData(new LuminaSheets(gd));
        var moved = data.Leves.Where(l => old.ById[l.Id].UnlockQuest != l.UnlockQuest)
            .GroupBy(l => (from: old.Hub(old.ById[l.Id].UnlockQuest)?.Name ?? "none", to: data.Hub(l.UnlockQuest)?.Name ?? "none"));
        foreach (var g in moved) Console.WriteLine($"unlock quest {g.Key.from} -> {g.Key.to}: {g.Count()} leves, e.g. {g.First().Name} ({g.First().Levemete}, {g.First().Place})");
        var res = gd.GetExcelSheet<ENpcResident>()!;
        foreach (var lv in gd.GetExcelSheet<Level>()!.Where(l => npcIds.Contains(l.Object.RowId)))
        {
            var m = lv.Map.ValueNullable;
            Console.WriteLine($"npc {lv.Object.RowId} {res.GetRow(lv.Object.RowId).Singular.ExtractText()}: level {lv.RowId} type {lv.Type} {m?.PlaceName.ValueNullable?.Name.ExtractText()} " +
                $"({(m is { } mm ? LeveMammet.LeveData.ToMapCoord(lv.X, mm.OffsetX, mm.SizeFactor) : 0):0.0}, {(m is { } m2 ? LeveMammet.LeveData.ToMapCoord(lv.Z, m2.OffsetY, m2.SizeFactor) : 0):0.0})");
        }
        var fc = JsonDocument.Parse(File.ReadAllText(fcPath)).RootElement;
        var arr = fc.ValueKind == JsonValueKind.Array ? fc : fc.GetProperty("results");
        var pairs = new Dictionary<(string kind, string game, string fc), int>();
        int same = 0, diff = 0;
        foreach (var e in arr.EnumerateArray())
        {
            var id = e.GetProperty("id").GetUInt32();
            if (!data.ById.TryGetValue(id, out var l)) continue;
            var issuer = e.GetProperty("issuer").GetString() ?? "";
            var loc = e.GetProperty("location");
            float.TryParse(loc.GetProperty("x").GetString(), System.Globalization.CultureInfo.InvariantCulture, out var fx);
            float.TryParse(loc.GetProperty("y").GetString(), System.Globalization.CultureInfo.InvariantCulture, out var fy);
            if (string.Equals(issuer, l.Levemete, StringComparison.OrdinalIgnoreCase) && l.Place == loc.GetProperty("name").GetString()
                && Math.Abs(l.X - fx) < 0.6 && Math.Abs(l.Y - fy) < 0.6) { same++; continue; }
            diff++;
            var key = (l.Kind.ToString(), $"{l.Levemete} ({l.Place})", $"{issuer} ({e.GetProperty("location").GetProperty("name").GetString()})");
            pairs[key] = pairs.GetValueOrDefault(key) + 1;
        }
        Console.WriteLine($"\ngiver name, zone and coordinates (within 0.6): {same} same as FFXIVCollect, {diff} different; " +
                          $"{data.GiversApplied} moved from the hand-in NPC to the giver, {data.GiverProblems.Count} givers not found");
        foreach (var p in data.GiverProblems.Take(10)) Console.WriteLine("  " + p);
        foreach (var id in new uint[] { 458 })
            if (data.ById.TryGetValue(id, out var x))
                Console.WriteLine($"  {x.Id} {x.Name}: from {x.Levemete}, {x.Place} ({x.X:0.0}, {x.Y:0.0}); hand in to {x.TurnInNpc}, {x.TurnInPlace}; unlock quest {x.UnlockQuest} {data.Hub(x.UnlockQuest)?.Name}");
        foreach (var p in pairs.OrderByDescending(p => p.Value)) Console.WriteLine($"  {p.Value,4}  {p.Key.kind,-8} game {p.Key.game,-45} FFXIVCollect {p.Key.fc}");
    }
}
