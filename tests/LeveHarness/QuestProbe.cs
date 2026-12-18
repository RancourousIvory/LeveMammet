using System;
using System.Linq;
using Lumina;
using Lumina.Excel.Sheets;
static class QuestProbe
{
    public static void Run(GameData gd)
    {
        var quests = gd.GetExcelSheet<Quest>()!;
        foreach (var q in quests.Where(q => q.Name.ExtractText().StartsWith("Leves of") || q.Name.ExtractText().Contains("Levequest")))
        {
            var loc = q.IssuerLocation.ValueNullable;
            var map = loc?.Map.ValueNullable;
            Console.WriteLine($"{q.RowId} '{q.Name.ExtractText()}' lvl {q.ClassJobLevel[0]} expansion {q.Expansion.RowId} issuerStart {q.IssuerStart.RowId} loc terr {loc?.Territory.RowId} map {map?.PlaceName.ValueNullable?.Name.ExtractText()} prev {string.Join(",", q.PreviousQuest.Select(p => p.RowId).Where(x => x != 0))}");
        }
    }
}
