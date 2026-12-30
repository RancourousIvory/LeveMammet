using System;
using System.Collections.Generic;
using System.Linq;

namespace LeveMammet;

public enum RowState { ToAccept, InJournal }

public enum ItemAction { Buy, Craft, Catch }

/// <summary>One leve in today's batch. <see cref="Times"/> is above 1 only for repeated Payroll leves.
/// <see cref="Ready"/> is set when you can hand it in with what's in your bags.</summary>
public sealed record BatchRow(LeveInfo Leve, PlanRow? Plan, RowState State, int Times, int Have, int Need, TurnIn? Ready = null)
{
    public bool Short => Need > Have;
}

/// <summary>Batch rows from one levemete, so the list reads as a route.</summary>
public sealed record BatchGroup(LeveInfo Anchor, List<BatchRow> Rows)
{
    public string Label => Anchor.Levemete.Length > 0
        ? $"{Anchor.Levemete}  {Anchor.Place} ({Anchor.X:0.0}, {Anchor.Y:0.0})"
        : Anchor.Place;
}

/// <summary>A turn-in item the batch needs more of than you carry. <see cref="World"/> has the cheapest listing on
/// the data center; <see cref="HomeCost"/> is the price on your home world (null when nothing is listed there).</summary>
public sealed record ShoppingLine(uint ItemId, string Item, bool Hq, int Short, int? UnitCost, ItemAction Action,
    string? World = null, int? HomeCost = null, long? Uploaded = null, bool FromVendor = false, int? VendorPrice = null,
    int? BuyUnitCost = null);

public sealed class Batch
{
    public List<BatchGroup> Groups { get; init; } = new();
    public List<ShoppingLine> Shopping { get; init; } = new();

    /// <summary>Leves you could also hand in now that didn't fit.</summary>
    public int MoreReady { get; init; }

    /// <summary>Allowances the new (not yet accepted) rows will use.</summary>
    public int NewAllowances { get; init; }

    /// <summary>Why the batch is short or empty, if it is.</summary>
    public string Note { get; init; } = "";

    public IEnumerable<BatchRow> Rows => Groups.SelectMany(g => g.Rows);
    public bool IsEmpty => Groups.Count == 0;

    /// <summary>Gross gil (what Payroll counts) for the whole batch, from plan prices.</summary>
    public int Gross => Rows.Sum(r => r.Ready?.Gil ?? (r.Plan?.Gross ?? 0) * r.Times);
    public int Net => Rows.Sum(r => r.Ready?.Gil ?? (r.Plan?.Net ?? 0) * r.Times);
}

/// <summary>
/// Picks what to do with the allowances you have now: leves already in the journal first, then up to <c>size</c>
/// allowances of new leves: the ones you can hand in right now (<see cref="TurnIns"/>), then the ones that use an item
/// on the "use first" list, both whatever the phase, then the current phase's. Grouped by levemete.
/// </summary>
public static class Batcher
{
    /// <summary>The game's journal holds at most 16 leves.</summary>
    public const int JournalMax = 16;

    /// <param name="tradeOrder">For phase 3: the material order (every crafter), or null for the level order of the
    /// phase's crafter.</param>
    /// <param name="listed">Leves that use an item on the "use first" list, in the order to do them.</param>
    public static Batch Build(LeveData data, PlanFile plan, PlayerSnapshot p, PhaseStatus phase,
        int allowances, IReadOnlyList<uint> journal, int size, IReadOnlySet<uint> skipped,
        IReadOnlyList<LeveInfo>? tradeOrder = null, RepeatRule? rule = null, IReadOnlyList<LeveInfo>? listed = null)
    {
        // (L) leves cost 10, so phase 5 always plans at least one when you have 10 allowances.
        var budget = Math.Min(allowances, Math.Max(0, (phase.Number == 5 ? Math.Max(size, 10) : size) - journal.Count));
        var room = JournalMax - journal.Count;
        var note = "";

        // The orders below know nothing about finished turn-ins: crafting one uses up the materials that put its leve
        // near the front. So what's ready goes first.
        var allReady = TurnIns.Ready(data, p, journal, skipped, rule);
        var ready = TurnIns.Fit(allReady, budget, room);
        var bags = new BagStock(p.ItemCount);
        foreach (var t in ready)
            bags.Take(t);
        var rows = ready.Where(t => t.InJournal).Select(t => ReadyRow(t, plan)).ToList();
        foreach (var id in journal)
            if (data.ById.TryGetValue(id, out var l) && rows.All(r => r.Leve.Id != id))
                rows.Add(Row(l, plan[id], RowState.InJournal, 1, bags));
        var fresh = ready.Where(t => !t.InJournal).ToList();
        rows.AddRange(fresh.Select(t => ReadyRow(t, plan)));
        var used = fresh.Sum(t => t.Leve.Cost);
        room -= fresh.Count;

        var taken = fresh.Select(t => t.Leve.Id).ToHashSet();
        bool Open(LeveInfo l) => !journal.Contains(l.Id) && !skipped.Contains(l.Id) && !taken.Contains(l.Id);

        foreach (var l in listed ?? [])
        {
            if (used >= budget || room == 0)
                break;
            if (!Open(l) || !p.CanTake(l) || used + l.Cost > budget)
                continue;
            rows.Add(Row(l, plan[l.Id], RowState.ToAccept, 1, bags));
            taken.Add(l.Id);
            used += l.Cost;
            room--;
        }

        if (phase.Number == 6)
        {
            var best = plan.Doc?.Spam
                .Select(id => data.ById.GetValueOrDefault(id))
                .FirstOrDefault(l => l != null && Open(l) && p.IsUnlocked(l.Id) && l.Level <= p.ClassLevel(l.ClassJobId));
            if (plan.Doc == null)
                note = "Gil leves need market prices (still being read).";
            else if (best == null)
                note = "No leve from the plan's gil list is open to you.";
            else if (budget > used && room > 0)
            {
                rows.Add(Row(best, plan.ForGil(best.Id), RowState.ToAccept, budget - used, bags));
                used = budget;
            }
        }
        else if (phase.Number == 3 && tradeOrder != null)
        {
            // The material order already groups leves by the material they retire; levemete grouping is display only.
            foreach (var l in tradeOrder)
            {
                if (used >= budget || room == 0)
                    break;
                if (!Open(l) || !p.CanTake(l) || used + l.Cost > budget)
                    continue;
                rows.Add(Row(l, plan[l.Id], RowState.ToAccept, 1, bags));
                used += l.Cost;
                room--;
            }
            if (used == 0 && budget > 0 && journal.Count == 0)
                note = "Nothing in the material order you can take now.";
        }
        else
        {
            var groups = Phases.Candidates(data, p, phase)
                .Select(g => Order(g.Where(Open), plan, phase.Number).ToList())
                .Where(g => g.Count > 0);
            foreach (var g in groups)
            {
                foreach (var l in g)
                {
                    if (used + l.Cost > budget || room == 0)
                        break;
                    rows.Add(Row(l, plan[l.Id], RowState.ToAccept, 1, bags));
                    used += l.Cost;
                    room--;
                }
                if (used >= budget || room == 0)
                    break;
            }
            if (used == 0 && budget > 0 && journal.Count == 0)
                note = phase.Number == 5 && allowances < 10 ? "(L) leves need 10 allowances each." : "Nothing in this phase you can take now.";
        }

        if (budget == 0 && journal.Count == 0)
            note = allowances == 0 ? "No allowances left." : "";

        return new Batch
        {
            Groups = Group(rows),
            Shopping = Shopping(rows),
            NewAllowances = used,
            Note = note,
            MoreReady = allReady.Count - ready.Count,
        };
    }

    /// <summary>Only what you can hand in with what's in your bags, for as many allowances as you have.</summary>
    public static Batch FromBag(PlanFile plan, IReadOnlyList<TurnIn> ready, IReadOnlyList<TurnIn> planned) => new()
    {
        Groups = Group(planned.Select(t => ReadyRow(t, plan)).ToList()),
        NewAllowances = planned.Where(t => !t.InJournal).Sum(t => t.Leve.Cost),
        MoreReady = ready.Count - planned.Count,
    };

    private static List<BatchGroup> Group(List<BatchRow> rows) =>
        rows.GroupBy(r => (r.Leve.Levemete, r.Leve.Map))
            // Journal leves first, then the order the rows were picked in.
            .OrderBy(g => g.Any(r => r.State == RowState.InJournal) ? 0 : 1)
            .Select(g => new BatchGroup(g.First().Leve, g.ToList()))
            .ToList();

    /// <summary>
    /// Within one levemete: (L) leves cheapest first; tradecraft lowest level first, then leves you can buy
    /// items for before "craft it" leves, then by net gil per allowance; other phases buy-before-craft, then
    /// net gil per allowance, then highest level.
    /// </summary>
    private static IEnumerable<LeveInfo> Order(IEnumerable<LeveInfo> leves, PlanFile plan, int phase) => phase switch
    {
        5 => leves.OrderByDescending(l => plan[l.Id]?.Net ?? int.MinValue),
        3 => leves.OrderBy(l => l.Level)
            .ThenBy(l => plan[l.Id]?.CraftIt == true ? 1 : 0)
            .ThenByDescending(l => plan[l.Id]?.NetPerAllowance ?? int.MinValue),
        _ => leves.OrderBy(l => plan[l.Id]?.CraftIt == true ? 1 : 0)
            .ThenByDescending(l => plan[l.Id]?.NetPerAllowance ?? int.MinValue)
            .ThenByDescending(l => l.Level),
    };

    private static BatchRow ReadyRow(TurnIn t, PlanFile plan) =>
        new(t.Leve, plan[t.Leve.Id], t.InJournal ? RowState.InJournal : RowState.ToAccept, 1, t.Items, t.Items, t);

    private static BatchRow Row(LeveInfo l, PlanRow? plan, RowState state, int times, BagStock bags)
    {
        if (plan is not { HasItem: true })
            return new BatchRow(l, plan, state, times, 0, 0);
        var need = plan.ItemsNeeded * times;
        return new BatchRow(l, plan, state, times, Have(plan, bags), need);
    }

    /// <summary>HQ turn-ins only count HQ items; NQ turn-ins accept either.</summary>
    private static int Have(PlanRow plan, BagStock bags)
    {
        var id = plan.ItemId!.Value;
        return plan.Hq ? bags.Count(id, true) : bags.Count(id, false) + bags.Count(id, true);
    }

    /// <summary>How many of one item these rows still need: for the leves you can't hand in yet, and for the turn-ins
    /// missing from the ones you can.</summary>
    public static int Short(IEnumerable<BatchRow> sameItem)
    {
        var waiting = sameItem.Where(r => r.Ready == null).ToList();
        return Math.Max(0, waiting.Sum(r => r.Need) - waiting.Select(r => r.Have).FirstOrDefault()) + sameItem.Sum(r => r.Ready?.More ?? 0);
    }

    private static List<ShoppingLine> Shopping(List<BatchRow> rows) =>
        rows.Where(r => r.Plan is { HasItem: true } && r.Ready is null or { More: > 0 })
            .GroupBy(r => (r.Plan!.ItemId!.Value, r.Plan.Hq))
            .Select(g =>
            {
                var first = g.First();
                var action = first.Leve.Kind == LeveKind.Field ? ItemAction.Catch
                    : first.Plan!.CraftIt ? ItemAction.Craft : ItemAction.Buy;
                return new ShoppingLine(g.Key.Item1, first.Plan!.Item, g.Key.Hq, Short(g), first.Plan.UnitCost, action,
                    first.Plan.BuyWorld, first.Plan.HomeUnitCost, first.Plan.Uploaded, first.Plan.FromVendor, first.Plan.VendorPrice,
                    first.Plan.BuyUnitCost);
            })
            .Where(s => s.Short > 0)
            .OrderBy(s => s.Action).ThenBy(s => s.Item)
            .ToList();
}
