using System;
using System.Collections.Generic;
using System.Linq;

namespace LeveMammet;

/// <summary>
/// A tradecraft leve you can hand in with what's in your bags: how many turn-ins you hold in each quality (up to what
/// the leve allows), and what they pay. HQ doubles both XP and gil. XP is 0 for a class at the level cap.
/// </summary>
public sealed record TurnIn(LeveInfo Leve, bool InJournal, int HqTimes, int NqTimes, long Xp, int Gil)
{
    public int Times => HqTimes + NqTimes;
    public int MaxTimes => Leve.Repeats + 1;
    public int Items => Times * Leve.TurnInQty;

    /// <summary>Turn-ins still missing from what the leve should get (<see cref="RepeatRule"/>). Handing it in without
    /// them gives up their XP.</summary>
    public int Missing { get; init; }

    /// <summary>Items to make or buy for the missing turn-ins, after the ones left over in your bags (<see cref="Part"/>).</summary>
    public int More { get; init; }
    public bool MoreHq { get; init; }

    /// <summary>Items held towards a missing turn-in, too few for one.</summary>
    public int Part { get; init; }

    /// <summary>Where to fetch items from first ("retainer Mimi: 3"), or "" when the bags hold them all.</summary>
    public string Fetch { get; init; } = "";

    public double XpPerAllowance => (double)Xp / Math.Max(1, Leve.Cost);
    public double GilPerAllowance => (double)Gil / Math.Max(1, Leve.Cost);

    /// <summary>"HQ ×3", "NQ ×1" or "HQ ×2 + NQ ×1", in items.</summary>
    public string Quality => HqTimes > 0 && NqTimes > 0
        ? $"HQ ×{HqTimes * Leve.TurnInQty} + NQ ×{NqTimes * Leve.TurnInQty}"
        : $"{(HqTimes > 0 ? "HQ" : "NQ")} ×{Items}";
}

/// <summary>A turn-in item you hold that a turn-in plan leaves out, and why.</summary>
public sealed record LeftOut(uint ItemId, string Item, string Why);

/// <summary>What's in your bags, less the items already promised to a leve, so no item is counted for two leves.</summary>
public sealed class BagStock(Func<uint, bool, int> count)
{
    private readonly Dictionary<(uint, bool), int> used = new();

    public int Count(uint item, bool hq) => Math.Max(0, count(item, hq) - used.GetValueOrDefault((item, hq)));

    public void Take(TurnIn t)
    {
        used[(t.Leve.TurnInItem, true)] = used.GetValueOrDefault((t.Leve.TurnInItem, true)) + t.HqTimes * t.Leve.TurnInQty + (t.MoreHq ? t.Part : 0);
        used[(t.Leve.TurnInItem, false)] = used.GetValueOrDefault((t.Leve.TurnInItem, false)) + t.NqTimes * t.Leve.TurnInQty + (t.MoreHq ? 0 : t.Part);
    }
}

/// <summary>
/// The one "can I hand this in right now?" check, used by today's leves, the crafting lists and the turn-in plan. It
/// looks only at the bags: the item and quality that are there, not the quality the gil plan would buy or craft.
/// </summary>
public static class TurnIns
{
    /// <summary>
    /// The turn-ins a leve can be handed right now, or null when there isn't enough for one. HQ goes first,
    /// unless the rule wants credit only. One turn-in is never made up of both qualities: they're separate stacks.
    /// </summary>
    public static TurnIn? Check(LeveInfo l, PlayerSnapshot p, BagStock bags, bool inJournal, RepeatRule? rule = null)
    {
        if (l.Kind != LeveKind.Trade || l.TurnInItem == 0 || l.TurnInQty <= 0)
            return null;
        var max = rule?.Wanted(l) ?? l.Repeats + 1;
        var hq = Math.Min(max, bags.Count(l.TurnInItem, true) / l.TurnInQty);
        var nq = Math.Min(max, bags.Count(l.TurnInItem, false) / l.TurnInQty);
        if (rule?.NqFirst == true)
            hq = Math.Min(max - nq, hq);
        else
            nq = Math.Min(max - hq, nq);
        if (hq + nq == 0)
            return null;
        return Paid(l, p, inJournal, hq, nq);
    }

    private static TurnIn Paid(LeveInfo l, PlayerSnapshot p, bool inJournal, int hq, int nq)
    {
        var pay = 2 * hq + nq;
        var xp = p.ClassLevel(l.ClassJobId) >= p.LevelCap ? 0 : (long)l.Exp * pay;
        return new TurnIn(l, inJournal, hq, nq, xp, l.Gil * pay);
    }

    /// <summary>The same leve with the items no other leve wants handed in too, up to the rule's limit: they're already
    /// made, so they pay even where making them wouldn't (max XP at the level cap).</summary>
    private static TurnIn WithSpare(TurnIn t, PlayerSnapshot p, RepeatRule rule, BagStock bags)
    {
        var l = t.Leve;
        var hq = Math.Clamp(bags.Count(l.TurnInItem, true) / l.TurnInQty, 0, Math.Max(0, rule.Limit(l) - t.Times));
        var nq = Math.Clamp(bags.Count(l.TurnInItem, false) / l.TurnInQty, 0, Math.Max(0, rule.Limit(l) - t.Times - hq));
        if (hq + nq == 0)
            return t;
        bags.Take(Paid(l, p, t.InJournal, hq, nq));
        return Paid(l, p, t.InJournal, t.HqTimes + hq, t.NqTimes + nq);
    }

    private static IOrderedEnumerable<TurnIn> Ranked(IEnumerable<TurnIn> turnIns) =>
        turnIns.OrderByDescending(t => t.InJournal).ThenByDescending(t => t.XpPerAllowance)
            .ThenByDescending(t => t.GilPerAllowance).ThenByDescending(t => t.HqTimes)
            .ThenBy(t => t.Leve.Level).ThenBy(t => t.Leve.Id);

    /// <summary>
    /// Every leve you can hand in now: the ones in your journal first (they cost no more allowances), then the ones you
    /// can accept, each by XP per allowance, then gil per allowance, then HQ before NQ. Leves wanting the same item
    /// share it: the better leve gets it.
    /// </summary>
    public static List<TurnIn> Ready(LeveData data, PlayerSnapshot p, IReadOnlyCollection<uint> journal, IReadOnlySet<uint> skipped,
        RepeatRule? rule = null)
    {
        var bags = new BagStock(p.ItemCount);
        var left = data.Leves
            .Where(l => l.Kind == LeveKind.Trade && (journal.Contains(l.Id) || (!skipped.Contains(l.Id) && p.CanTake(l))))
            .Select(l => Check(l, p, bags, journal.Contains(l.Id), rule)).OfType<TurnIn>().ToList();
        var ready = new List<TurnIn>();
        while (left.Count > 0)
        {
            var best = Ranked(left).First();
            ready.Add(best);
            bags.Take(best);
            left.Remove(best);
            // Only leves wanting the same item can have changed.
            for (var i = left.Count - 1; i >= 0; i--)
                if (left[i].Leve.TurnInItem == best.Leve.TurnInItem)
                {
                    if (Check(left[i].Leve, p, bags, left[i].InJournal, rule) is { } again)
                        left[i] = again;
                    else
                        left.RemoveAt(i);
                }
        }
        if (rule != null)
            ready = Ranked(ready.Select(t => WithSpare(t, p, rule, bags)).ToList()).ToList();
        // What's missing comes last: only then is it known which items no leve can use.
        for (var i = 0; rule != null && i < ready.Count; i++)
        {
            ready[i] = WithMissing(ready[i], rule, bags);
            if (ready[i].Part > 0)
                bags.Take(ready[i] with { HqTimes = 0, NqTimes = 0 });
        }
        return ready;
    }

    private static TurnIn WithMissing(TurnIn t, RepeatRule rule, BagStock bags)
    {
        var missing = rule.Wanted(t.Leve) - t.Times;
        if (missing <= 0)
            return t;
        var hq = rule.Hq(t.Leve);
        var part = Math.Min(bags.Count(t.Leve.TurnInItem, hq), missing * t.Leve.TurnInQty);
        return t with { Missing = missing, MoreHq = hq, Part = part, More = missing * t.Leve.TurnInQty - part };
    }

    /// <summary>
    /// The ready leves to do now: every one in the journal, then new ones in order while the allowances last.
    /// </summary>
    /// <param name="room">Also stop at this many new leves (today's leves: the free journal slots).</param>
    public static List<TurnIn> Fit(IEnumerable<TurnIn> ready, int allowances, int room = int.MaxValue)
    {
        var fit = new List<TurnIn>();
        foreach (var t in ready)
        {
            if (!t.InJournal)
            {
                if (room <= 0 || t.Leve.Cost > allowances)
                    continue;
                allowances -= t.Leve.Cost;
                room--;
            }
            fit.Add(t);
        }
        return fit;
    }

    /// <summary>
    /// Which of the planned turn-ins' items have to be fetched first: the bags are used up first, in plan order, then the
    /// retainers and saddlebag, the place with the most of the item first. Each turn-in gets its <see cref="TurnIn.Fetch"/>.
    /// </summary>
    public static (List<TurnIn> Planned, List<FetchLine> Fetch) Fetches(IReadOnlyList<TurnIn> planned, Func<uint, bool, int> bags, AwayStock away)
    {
        var bagLeft = new Dictionary<(uint, bool), int>();
        var stackLeft = away.Stacks.Select(s => s.Qty).ToArray();
        var lines = new Dictionary<(string, uint, bool), int>();
        var list = new List<TurnIn>();
        foreach (var t in planned)
        {
            var l = t.Leve;
            var from = new Dictionary<string, int>();
            foreach (var (hq, times) in new[] { (true, t.HqTimes), (false, t.NqTimes) })
            {
                var key = (l.TurnInItem, hq);
                var need = times * l.TurnInQty;
                var inBag = Math.Min(need, bagLeft.TryGetValue(key, out var b) ? b : bags(l.TurnInItem, hq));
                bagLeft[key] = (bagLeft.TryGetValue(key, out var b2) ? b2 : bags(l.TurnInItem, hq)) - inBag;
                need -= inBag;
                var order = Enumerable.Range(0, stackLeft.Length)
                    .Where(i => away.Stacks[i].Item == l.TurnInItem && away.Stacks[i].Hq == hq && stackLeft[i] > 0)
                    .GroupBy(i => away.Stacks[i].Where).OrderByDescending(g => g.Sum(i => stackLeft[i]));
                foreach (var g in order)
                    foreach (var i in g)
                    {
                        if (need == 0)
                            break;
                        var take = Math.Min(need, stackLeft[i]);
                        stackLeft[i] -= take;
                        need -= take;
                        from[g.Key] = from.GetValueOrDefault(g.Key) + take;
                        lines[(g.Key, l.TurnInItem, hq)] = lines.GetValueOrDefault((g.Key, l.TurnInItem, hq)) + take;
                    }
            }
            list.Add(from.Count == 0 ? t : t with { Fetch = string.Join(", ", from.Select(f => $"{f.Key}: {f.Value}")) });
        }
        var names = planned.GroupBy(t => t.Leve.TurnInItem).ToDictionary(g => g.Key, g => g.First().Leve.TurnInName);
        return (list, lines.Select(x => new FetchLine(x.Key.Item1, x.Key.Item2, names[x.Key.Item2], x.Key.Item3, x.Value))
            .OrderBy(f => f.Where).ThenBy(f => f.Name).ToList());
    }

    /// <summary>Turn-in items you hold that the plan doesn't use, each with the reason for its most promising leve.</summary>
    /// <param name="elsewhere">Item → where else it is ("Armoury Chest", "saddlebag"), or "": those can't be handed in from there.</param>
    public static List<LeftOut> NotPlanned(LeveData data, PlayerSnapshot p, IReadOnlyList<TurnIn> ready, IReadOnlyList<TurnIn> planned,
        IReadOnlySet<uint> skipped, Func<uint, string> elsewhere)
    {
        var plannedItems = planned.Select(t => t.Leve.TurnInItem).ToHashSet();
        var readyItems = ready.Select(t => t.Leve.TurnInItem).ToHashSet();
        var list = new List<LeftOut>();
        foreach (var g in data.Leves.Where(l => l.Kind == LeveKind.Trade && l.TurnInItem != 0 && !plannedItems.Contains(l.TurnInItem))
                     .GroupBy(l => l.TurnInItem))
        {
            int hq = p.ItemCount(g.Key, true), nq = p.ItemCount(g.Key, false);
            var place = elsewhere(g.Key);
            if (hq + nq == 0 && place.Length == 0)
                continue;
            var open = g.Where(l => !p.IsDone(l.Id)).OrderBy(l => l.Level).ToList();
            if (open.Count == 0)
            {
                if (hq + nq > 0)
                    list.Add(new LeftOut(g.Key, g.First().TurnInName, $"{g.First().Name} is already done"));
                continue;
            }
            var l = open.FirstOrDefault(p.CanTake) ?? open[0];
            string why;
            if (readyItems.Contains(g.Key))
                why = "ready, but no allowance left for it";
            else if (!p.IsUnlocked(l.Id))
                why = $"{l.Name}: its levemete isn't open to you yet";
            else if (!p.CanTake(l))
                why = $"{l.Name} needs {LeveData.Abbr(l.ClassJobId)} {l.Level}";
            else if (skipped.Contains(l.Id))
                why = $"{l.Name} is skipped";
            else if (place.Length > 0)
                why = $"{l.Name}: move it from your {place} to your bags";
            else
                why = $"{l.Name} needs {l.TurnInQty} of one quality; you have {hq} HQ and {nq} NQ";
            list.Add(new LeftOut(g.Key, l.TurnInName, why));
        }
        return list.OrderBy(x => x.Item).ToList();
    }
}
