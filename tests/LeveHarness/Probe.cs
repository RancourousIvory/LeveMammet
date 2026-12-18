using System;
using System.Linq;
using Lumina;
using Lumina.Excel.Sheets;
static class Probe
{
    public static void Run(GameData gd, uint[] ids)
    {
        var s = gd.GetExcelSheet<Leve>()!;
        var npc = gd.GetExcelSheet<ENpcResident>()!;
        string N(uint id) => npc.TryGetRow(id, out var r) ? r.Singular.ExtractText() : $"#{id}";
        string L(Level? l) => l is { } v ? $"{N(v.Object.RowId)} @ {v.Map.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText()} (type {v.Type}, obj {v.Object.RowId})" : "-";
        foreach (var id in ids)
        {
            var l = s.GetRow(id);
            Console.WriteLine($"{id} {l.Name.ExtractText()} Lv{l.ClassJobLevel}\n  LevelLevemete: {L(l.LevelLevemete.ValueNullable)}\n  LevelStart:    {L(l.LevelStart.ValueNullable)}\n" +
                $"  LeveClient:    {l.LeveClient.ValueNullable?.Name.ExtractText()}\n  PlaceNameIssued: {l.PlaceNameIssued.ValueNullable?.Name.ExtractText()}  StartZone: {l.PlaceNameStartZone.ValueNullable?.Name.ExtractText()}  Town: {l.Town.RowId}");
        }
    }
}
