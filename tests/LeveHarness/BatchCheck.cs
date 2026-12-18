using System;
using System.Collections.Generic;
using System.Linq;
using LeveMammet;

/// <summary>Builds today's batch for every phase from plan.json, with a made-up inventory.</summary>
static class BatchCheck
{
    public static void Run(LeveData data, HashSet<uint> done, string planPath)
    {
        var plan = new PlanFile();
        plan.Refresh(planPath, DateTime.UtcNow, force: true);
        Console.WriteLine($"\nplan.json: {(plan.Doc != null ? $"{plan.Doc.Rows.Count} rows, spam {string.Join(",", plan.Doc.Spam.Take(3))}, prices {plan.Doc.Meta.PricesAt:yyyy-MM-dd}" : plan.Problem)}");

        // Pretend we carry one of every turn-in item, HQ and NQ, so have/need shows partial cover.
        var snap = new PlayerSnapshot { IsDone = done.Contains, ClassLevel = _ => 100, CombatLevel = 100, GrandCompany = 3, ItemCount = (_, _) => 1 };
        var phases = Phases.Compute(data, snap);
        var skipped = new HashSet<uint>();

        foreach (var ph in phases)
        {
            var allowances = ph.Number == 5 ? 25 : 40;
            Console.WriteLine($"-- phase {ph.Number} {ph.Focus}, {allowances} allowances, size 6");
            Print(Batcher.Build(data, plan, snap, ph, allowances, [], 6, skipped));
        }

        // Two leves already accepted: they come first and use 2 of the 6.
        var cul = phases[2];
        var held = Phases.Candidates(data, snap, cul).SelectMany(g => g).Skip(20).Take(2).Select(l => l.Id).ToList();
        Console.WriteLine($"-- phase 3 with 2 leves in the journal, one skipped");
        skipped.Add(Phases.Candidates(data, snap, cul).First().First().Id);
        Print(Batcher.Build(data, plan, snap, cul, 40, held, 6, skipped));

        Console.WriteLine("-- phase 3 with 3 allowances, no plan.json");
        Print(Batcher.Build(data, new PlanFile(), snap, cul, 3, [], 6, new HashSet<uint>()));
    }

    static void Print(Batch b)
    {
        foreach (var g in b.Groups)
        {
            Console.WriteLine($"   [{g.Label}]");
            foreach (var r in g.Rows)
                Console.WriteLine($"     {(r.State == RowState.InJournal ? "J" : " ")} Lv{r.Leve.Level,3} {r.Leve.Name,-38} {(r.Times > 1 ? $"x{r.Times} " : "")}{(r.Plan is { HasItem: true } p ? $"{p.Mode} {r.Have}/{r.Need} {p.Item}{(p.CraftIt ? " CRAFT" : "")}" : "")}  net {r.Plan?.Net}");
        }
        foreach (var s in b.Shopping)
            Console.WriteLine($"     {s.Action} {s.Short}x {(s.Hq ? "HQ " : "")}{s.Item} @{s.UnitCost}");
        Console.WriteLine($"     new allowances {b.NewAllowances}, gross {b.Gross:N0}, net {b.Net:N0}{(b.Note.Length > 0 ? ", note: " + b.Note : "")}");
    }
}
