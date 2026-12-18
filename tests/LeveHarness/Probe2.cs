using System;
using System.Linq;
using Lumina;
using Lumina.Excel.Sheets;
static class Probe2
{
    public static void Run(GameData gd, string[] names)
    {
        var res = gd.GetExcelSheet<ENpcResident>()!;
        var bas = gd.GetExcelSheet<ENpcBase>()!;
        var ga = gd.GetExcelSheet<GuildleveAssignment>()!;
        foreach (var r in res.Where(r => names.Contains(r.Singular.ExtractText(), StringComparer.OrdinalIgnoreCase)))
        {
            if (!bas.TryGetRow(r.RowId, out var b)) continue;
            var data = b.ENpcData.Select(d => d.RowId).Where(d => d != 0).ToArray();
            Console.WriteLine($"{r.Singular.ExtractText()} {r.RowId}: {string.Join(" ", data)}");
            foreach (var d in data)
                if (d >> 16 == 0x0006 || ga.HasRow(d))
                    if (ga.TryGetRow(d, out var g))
                        Console.WriteLine($"  GuildleveAssignment {d}: type {g.Type} quest {string.Join(",", g.Quest.Select(q => q.RowId))}");
        }
    }
}
