using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;

namespace LeveMammet;

/// <summary>Public worlds by data center, from the game's World sheet, for the market settings.</summary>
public static class Worlds
{
    private static SortedDictionary<string, List<string>>? byDc;

    public static SortedDictionary<string, List<string>> ByDataCenter()
    {
        if (byDc != null)
            return byDc;
        byDc = new SortedDictionary<string, List<string>>();
        foreach (var w in Plugin.DataManager.GetExcelSheet<World>())
        {
            if (!w.IsPublic || w.DataCenter.RowId == 0 || !w.DataCenter.IsValid)
                continue;
            var dc = w.DataCenter.Value.Name.ExtractText();
            var name = w.Name.ExtractText();
            if (dc.Length == 0 || name.Length == 0)
                continue;
            if (!byDc.TryGetValue(dc, out var list))
                byDc[dc] = list = new List<string>();
            list.Add(name);
        }
        foreach (var list in byDc.Values)
            list.Sort();
        return byDc;
    }
}
