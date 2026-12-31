using System.Collections.Generic;
using System.Linq;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace LeveMammet;

/// <summary>Public worlds by data center, from the game's World sheet, for the market settings.</summary>
public static class Worlds
{
    /// <summary>
    /// The World sheet has two data center columns. The first, Lumina's World.DataCenter, holds one data center for the
    /// whole region (Aether for every North American world). The second is the world's own. Lumina has no name for it
    /// yet, so it is read by position: a generated "Unknown0" would vanish once it gets one.
    /// </summary>
    private const int OwnDataCenterColumn = 3;

#if !LEVE_HARNESS
    private static SortedDictionary<string, List<string>>? byDc;

    public static SortedDictionary<string, List<string>> ByDataCenter() => byDc ??= Build(Plugin.DataManager.Excel);
#endif

    public static SortedDictionary<string, List<string>> Build(ExcelModule excel)
    {
        var byDc = new SortedDictionary<string, List<string>>();
        var raw = excel.GetSheet<RawRow>(name: "World");
        var dataCenters = excel.GetSheet<WorldDCGroupType>();
        foreach (var w in excel.GetSheet<World>())
        {
            if (!w.IsPublic)
                continue;
            var id = System.Convert.ToUInt32(raw.GetRow(w.RowId).ReadColumn(OwnDataCenterColumn));
            // Universalis has no prices for the cloud test data center.
            if (id == 0 || !dataCenters.TryGetRow(id, out var row) || row.IsCloud)
                continue;
            var dc = row.Name.ExtractText();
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
