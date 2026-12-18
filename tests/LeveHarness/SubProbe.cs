using System;
using System.Linq;
using Lumina.Data;
using Lumina.Excel.Sheets;

/// <summary>--subprobe: company craft types and draft categories, with how many sequences each has.</summary>
public static class SubProbe
{
    public static void ProbeNames(Lumina.GameData gd, string[] names)
    {
        var items = gd.GetExcelSheet<Item>()!;
        var recipes = gd.GetExcelSheet<Recipe>()!;
        var seqs = gd.GetExcelSheet<CompanyCraftSequence>()!;
        foreach (var it in items.Where(i => names.Any(n => i.Name.ExtractText().Contains(n, StringComparison.OrdinalIgnoreCase))))
        {
            Console.WriteLine($"{it.RowId} {it.Name.ExtractText()} (ui cat {it.ItemUICategory.ValueNullable?.Name.ExtractText()}, untradable {it.IsUntradable})");
            foreach (var r in recipes.Where(r => r.ItemResult.RowId == it.RowId))
                Console.WriteLine($"   recipe {r.RowId} craft type {r.CraftType.RowId}: " + string.Join(", ", Enumerable.Range(0, r.Ingredient.Count).Where(i => r.Ingredient[i].RowId != 0 && r.AmountIngredient[i] > 0).Select(i => $"{r.AmountIngredient[i]}x {r.Ingredient[i].Value.Name.ExtractText()}")));
            foreach (var s in seqs.Where(s => s.ResultItem.RowId == it.RowId))
            {
                var supplies = s.CompanyCraftPart.Where(p => p.RowId != 0).SelectMany(p => p.Value.CompanyCraftProcess.Where(x => x.RowId != 0))
                    .SelectMany(pr => pr.Value.SupplyItem.Where(x => x.RowId != 0).Select(x => x.Value.Item.Value.Name.ExtractText())).Where(n => n.Length > 0).Distinct();
                Console.WriteLine($"   company craft {s.RowId} type {s.CompanyCraftType.RowId}: {string.Join(", ", supplies)}");
            }
        }
    }

    public static void Run(Lumina.GameData gd)
    {
        var seqs = gd.GetExcelSheet<CompanyCraftSequence>()!.Where(s => s.ResultItem.RowId != 0).ToList();
        foreach (var t in gd.GetExcelSheet<CompanyCraftType>()!)
            Console.WriteLine($"type {t.RowId} '{t.Name.ExtractText()}': {seqs.Count(s => s.CompanyCraftType.RowId == t.RowId)} sequences");
        foreach (var c in gd.GetExcelSheet<CompanyCraftDraftCategory>()!)
            Console.WriteLine($"draft cat {c.RowId} '{c.Name.ExtractText()}': {seqs.Count(s => s.CompanyCraftDraftCategory.RowId == c.RowId)} sequences");
        foreach (var s in seqs.Where(s => s.CompanyCraftType.ValueNullable?.Name.ExtractText().Contains("ubmersible") == true || s.CompanyCraftDraftCategory.RowId == 2).Take(4))
            Console.WriteLine($"  e.g. {s.ResultItem.Value.Name.ExtractText()} type {s.CompanyCraftType.RowId} cat {s.CompanyCraftDraftCategory.RowId}");
    }
}
