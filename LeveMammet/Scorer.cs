using System;
using System.Collections.Generic;
using System.Linq;

namespace LeveMammet;

/// <summary>
/// Prices every leve from market data, NPC vendor prices and the game's rewards: the C# port of leve-plan's
/// update.py score() and page_data() (rows, the gil list, meta). The harness checks it gives the same rows as
/// update.py on the same price files (--parity).
/// </summary>
public static class Scorer
{
    public const int SpamMinSalesPerDay = 10;
    public const int SpamCount = 12;

    /// <param name="vendors">Item id → NPC vendor price (NQ), for items sold in a gil shop.</param>
    /// <param name="locked">Leves this character can't take yet (kept off the gil list); null: none.</param>
    /// <param name="coster">Prices crafting from ingredients (held ones free); null: update.py's rule instead
    /// (buy, and flag "craft it" when the price is far above the reward and it hardly sells).</param>
    /// <param name="turnIns">How many turn-ins a leve must get whatever they cost (<see cref="RepeatRule"/>), or null where
    /// gil decides. The gil list always goes by gil.</param>
    public static PlanDoc Score(LeveData data, MarketStore market, IReadOnlyDictionary<uint, int> vendors,
        IReadOnlySet<uint>? locked, string dataCenter, string homeWorld, DateTimeOffset now, CraftCoster? coster = null,
        Func<LeveInfo, int?>? turnIns = null)
    {
        var rows = new List<PlanRow>();
        foreach (var l in data.Leves.OrderBy(l => l.Id))
        {
            var row = Row(data, l, market, vendors, coster, turnIns?.Invoke(l));
            if (row != null)
                rows.Add(row);
        }

        // The gil list repeats one leve every day, so held materials would soon run out: rank it on crafting
        // with nothing held.
        var ranked = rows;
        if (turnIns != null || coster is { Held.Count: > 0 })
        {
            var bare = coster?.WithoutHeld();
            ranked = data.Leves.OrderBy(l => l.Id).Select(l => Row(data, l, market, vendors, bare)).OfType<PlanRow>().ToList();
        }
        var spam = ranked.Where(x => x.Kind == "Tradecraft" && x.Cost == 1 && !(locked?.Contains(x.Id) ?? false)
                                   && x.NetPerAllowance is > 0 && (x.Velocity ?? 0) >= SpamMinSalesPerDay)
            .OrderByDescending(x => x.GrossPerAllowance!.Value + x.NetPerAllowance!.Value)
            .Take(SpamCount).Select(x => x.Id).ToList();

        var fts = rows.Where(x => x.Fetched != null).Select(x => x.Fetched!.Value).ToList();
        DateTimeOffset? Iso(long? s) => s is { } v ? DateTimeOffset.FromUnixTimeSeconds(v) : null;
        return new PlanDoc
        {
            Schema = 1,
            Rows = rows,
            Spam = spam,
            GilRows = turnIns == null ? new()
                : spam.Select(id => Row(data, data.ById[id], market, vendors, coster)).OfType<PlanRow>().ToDictionary(x => x.Id),
            Meta = new PlanMeta
            {
                DataCenter = dataCenter,
                Home = market.Home.Count > 0 ? homeWorld : "",
                PricesAt = fts.Count > 0 ? Iso(fts.Min()) : null,
                PricesNewest = fts.Count > 0 ? Iso(fts.Max()) : null,
                BuiltAt = now,
            },
        };
    }

    private static PlanRow? Row(LeveData data, LeveInfo l, MarketStore market, IReadOnlyDictionary<uint, int> vendors,
        CraftCoster? coster, int? turnIns = null)
    {
        var kind = l.Kind switch
        {
            LeveKind.Trade => "Tradecraft",
            LeveKind.Field => "Fieldcraft",
            _ => "Battlecraft",
        };
        var r = new PlanRow
        {
            Id = l.Id, Name = l.Name, Kind = kind, Gil = l.Gil, Cost = l.Cost, TurnIns = l.Repeats + 1,
            Who = l.Levemete, Location = l.Place,
        };
        var g = l.Gil;
        if (l.Kind == LeveKind.Trade && l.TurnInItem != 0)
        {
            r.ItemId = l.TurnInItem;
            r.Item = l.TurnInName;
            var q = l.TurnInQty;
            r.Qty = q;
            r.ExtraTurnIns = (turnIns ?? 1) - 1;
            var key = l.TurnInItem.ToString();
            var p = market.Dc.GetValueOrDefault(key);
            var (nq, _) = UnitPrice(p, false, q * (turnIns ?? 1));
            var (hq, hqAv) = UnitPrice(p, true, q * (turnIns ?? r.TurnIns));
            // NPC vendors sell NQ, as many as you like: use them when cheaper than the market's NQ.
            int? vendor = vendors.TryGetValue(l.TurnInItem, out var vp) ? vp : null;
            r.VendorPrice = vendor;
            var fromVendor = vendor != null && (nq == null || vendor < nq);
            if (fromVendor)
                nq = vendor;

            var opts = new List<(string Mode, double Net, double Unit)>();
            if (hq != null)
                opts.Add(("HQ", 2.0 * g - hq.Value * q, hq.Value));
            if (nq != null)
                opts.Add(("NQ", g - nq.Value * q, nq.Value));
            if (opts.Count > 0)
            {
                var best = opts.MaxBy(o => o.Net);  // first of equals, as Python's max
                double extra = 0;
                var extraN = 0;
                if (turnIns is { } settled)
                {
                    // The number is settled: every turn-in in the better quality, paying or not.
                    extraN = settled - 1;
                    extra = best.Net * extraN;
                }
                else if (hq != null && r.TurnIns > 1)
                {
                    var per = 2.0 * g - hq.Value * q;
                    if (per > 0)
                    {
                        extraN = Math.Min(r.TurnIns - 1, hqAv > 0 ? Math.Max(0, (int)Math.Floor((double)hqAv / q) - 1) : r.TurnIns - 1);
                        extra = per * extraN;
                    }
                }
                var isHq = best.Mode == "HQ";
                // The same quality and amount bought on the home world only (null: nothing listed or sold there).
                var (home, _) = UnitPrice(market.Home.GetValueOrDefault(key), isHq, q * (turnIns ?? (isHq ? r.TurnIns : 1)));
                r.HomeUnitCost = home is { } h ? (int)Math.Round(h) : null;
                r.BuyWorld = CheapestWorld(p, isHq);
                r.Source = fromVendor && !isHq ? "vendor" : "market";
                if (r.Source == "vendor")
                {
                    r.BuyWorld = null;
                    r.HomeUnitCost = null;
                }
                r.Mode = best.Mode;
                r.UnitCost = (int)Math.Round(best.Unit);
                r.Net = (int)Math.Round(best.Net + extra);
                r.ExtraTurnIns = extraN;
                r.Gross = (int)Math.Round((double)(isHq ? 2 : 1) * g + (isHq || turnIns == null ? 2.0 : 1.0) * g * extraN);
                r.Velocity = Math.Round((p?.HqSaleVelocity ?? 0) + (p?.NqSaleVelocity ?? 0), 1);
            }
            // When the item was last fetched, and when a player last uploaded its market (Unix seconds).
            r.Fetched = market.Fetched["dc"].TryGetValue(key, out var f) && (long)f != 0 ? (long)f : null;
            r.Uploaded = p?.LastUploadTime is > 0 and var up ? up / 1000 : null;
            r.UploadedHome = market.Home.GetValueOrDefault(key)?.LastUploadTime is > 0 and var uh ? uh / 1000 : null;
            if (coster == null)
                // "Craft it": the market price is far above the reward and it hardly sells.
                r.CraftIt = r.UnitCost is { } u && (long)u * q > 6L * Math.Max(g, 1) && (r.Velocity ?? 0) < 1;
            else
                PriceCraft(r, l, g, q, coster, turnIns);
        }
        else
        {
            if (l.Kind == LeveKind.Field && l.FieldItem != 0)
            {
                r.ItemId = l.FieldItem;
                r.Item = l.FieldItemName;
                r.Qty = l.FieldItemQty;
            }
            r.Net = g;
            r.Gross = g;
        }
        if (r.Net is { } n)
            r.NetPerAllowance = (int)Math.Round((double)n / l.Cost);
        if (r.Gross is { } gr)
            r.GrossPerAllowance = (int)Math.Round((double)gr / l.Cost);
        return r;
    }

    /// <summary>
    /// Crafting instead of buying: what the ingredients cost (held ones free, each the cheaper of buying or crafting).
    /// When that nets more than buying, the row switches to crafting. A craft counts as HQ when the recipe can be HQ
    /// and your crafter is <see cref="CraftCoster.HqMargin"/> levels above it; then repeat turn-ins are crafted too
    /// when each extra one still pays, or <paramref name="want"/> of them in either quality when that's given.
    /// </summary>
    private static void PriceCraft(PlanRow r, LeveInfo l, int g, int q, CraftCoster coster, int? want)
    {
        r.BuyUnitCost = r.UnitCost;
        r.CraftIt = false;
        if (coster.TopRecipe(l.TurnInItem, l.ClassJobId) is not { } recipe)
            return;
        var one = coster.Craft(recipe, q, new Dictionary<uint, int>(), new List<CraftStep>());
        if (one == null)
            return;
        r.CraftUnitCost = (int)Math.Round(one.Value / q);
        var hq = coster.CraftsHq(recipe);
        var per = (hq ? 2.0 : 1.0) * g;
        var turnIns = 1;
        var cost = one.Value;
        if (want is { } w)
        {
            if (coster.Craft(recipe, q * w, new Dictionary<uint, int>(), new List<CraftStep>()) is not { } total)
                return;
            turnIns = w;
            cost = total;
        }
        else if (hq && r.TurnIns > 1)
        {
            var all = coster.Craft(recipe, q * r.TurnIns, new Dictionary<uint, int>(), new List<CraftStep>());
            if (all != null && per * (r.TurnIns - 1) - (all.Value - one.Value) > 0)
            {
                turnIns = r.TurnIns;
                cost = all.Value;
            }
        }
        var net = per * turnIns - cost;
        if (r.Net != null && net <= r.Net)
            return;
        var taken = new Dictionary<uint, int>();
        coster.Craft(recipe, q * turnIns, taken, new List<CraftStep>());
        r.Source = "craft";
        r.CraftIt = true;
        r.Mode = hq ? "HQ" : "NQ";
        r.UnitCost = (int)Math.Round(cost / (q * turnIns));
        r.Net = (int)Math.Round(net);
        r.Gross = (int)Math.Round(per * turnIns);
        r.ExtraTurnIns = turnIns - 1;
        r.HeldUsed = taken.Values.Sum();
        r.BuyWorld = null;
        r.HomeUnitCost = null;
    }

    /// <summary>Average price of the cheapest listings that cover <paramref name="need"/> units; else the median of recent sales.</summary>
    public static (double? Price, int Available) UnitPrice(MarketItem? p, bool hq, int need)
    {
        if (p == null)
            return (null, 0);
        var ls = p.Listings.Where(x => x.Hq == hq).OrderBy(x => x.PricePerUnit).ToList();
        var avail = ls.Sum(x => x.Quantity);
        if (ls.Count > 0)
        {
            int got = 0;
            double cost = 0;
            foreach (var x in ls)
            {
                var take = Math.Min(x.Quantity, need - got);
                cost += (double)take * x.PricePerUnit;
                got += take;
                if (got >= need)
                    break;
            }
            if (got >= need)
                return (cost / need, avail);
            return ((cost + (double)(need - got) * ls[^1].PricePerUnit) / need, avail);
        }
        var hist = p.RecentHistory.Where(x => x.Hq == hq).Select(x => (double)x.PricePerUnit).OrderBy(x => x).ToList();
        if (hist.Count > 0)
            return (hist.Count % 2 == 1 ? hist[hist.Count / 2] : (hist[hist.Count / 2 - 1] + hist[hist.Count / 2]) / 2, 0);
        return (null, 0);
    }

    /// <summary>World of the cheapest current listing of that quality, or null.</summary>
    public static string? CheapestWorld(MarketItem? p, bool hq) =>
        p?.Listings.Where(x => x.Hq == hq && !string.IsNullOrEmpty(x.WorldName)).MinBy(x => x.PricePerUnit)?.WorldName;
}
