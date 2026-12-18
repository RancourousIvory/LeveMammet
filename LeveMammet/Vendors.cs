using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;

namespace LeveMammet;

/// <summary>An NPC who sells an item for gil, and where they stand.</summary>
public sealed record VendorSpot(string Npc, string Place, uint Territory, uint Map, float X, float Y)
{
    public bool HasLocation => Map != 0;
    public override string ToString() => HasLocation ? $"{Npc}, {Place} ({X:0.0}, {Y:0.0})" : $"{Npc} (location not in the game's tables)";
}

/// <summary>
/// Which NPCs sell an item for gil, from the game data: GilShopItem lists each shop's items, and an NPC opens a shop
/// directly (ENpcData), through a menu (TopicSelect), a pre-handler (PreHandler) or a custom talk script (CustomTalk).
/// Built on first use. Scorer decides whether a vendor is cheaper than the market; this only says where.
/// </summary>
public sealed class VendorIndex(ISheets sheets)
{
    private const uint GilShopFirst = 0x40000, GilShopLast = 0x4FFFF;
    private const uint CustomTalkFirst = 0xB0000, CustomTalkLast = 0xBFFFF;
    private const uint TopicSelectFirst = 0x320000, TopicSelectLast = 0x32FFFF;
    private const uint PreHandlerFirst = 0x360000, PreHandlerLast = 0x36FFFF;

    private Dictionary<uint, List<VendorSpot>>? byItem;

    public int Items => Index.Count;

    /// <summary>Items whose shop an NPC opens, but no Level row places that NPC (diagnostics).</summary>
    public HashSet<uint> NpcWithoutSpot { get; } = new();

    /// <summary>Items in a gil shop that no NPC opens by any route followed here (diagnostics).</summary>
    public HashSet<uint> ShopWithoutNpc { get; } = new();

    /// <summary>Item id → NPC vendor price (Item.PriceMid) for every item in any gil shop (GilShopItem).</summary>
    public static Dictionary<uint, int> GilShopPrices(ISheets sheets)
    {
        var items = sheets.Sheet<Item>();
        var prices = new Dictionary<uint, int>();
        foreach (var shop in sheets.Subrows<GilShopItem>())
        foreach (var sub in shop)
            if (sub.Item.RowId != 0 && !prices.ContainsKey(sub.Item.RowId) && items.TryGetRow(sub.Item.RowId, out var it) && it.PriceMid > 0)
                prices[sub.Item.RowId] = (int)it.PriceMid;
        return prices;
    }

    /// <summary>
    /// <see cref="GilShopPrices"/> for the items some NPC actually sells: a gil shop no NPC opens (by the routes
    /// followed here) doesn't count, so the plan never says "buy from a vendor" for an item nobody sells
    /// (Hi-Potion of Strength and 64 others on 2026-12-12). Faded Copy Check applies the same rule.
    /// </summary>
    public Dictionary<uint, int> Prices() =>
        GilShopPrices(sheets).Where(kv => Index.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);

    public IReadOnlyList<VendorSpot> For(uint itemId) => Index.TryGetValue(itemId, out var l) ? l : [];

    private Dictionary<uint, List<VendorSpot>> Index => byItem ??= Build();

    private Dictionary<uint, List<VendorSpot>> Build()
    {
        // shop -> items
        var shopItems = new Dictionary<uint, List<uint>>();
        foreach (var shop in sheets.Subrows<GilShopItem>())
        foreach (var sub in shop)
        {
            if (sub.Item.RowId == 0) continue;
            if (!shopItems.TryGetValue(shop.RowId, out var list))
                shopItems[shop.RowId] = list = new List<uint>();
            list.Add(sub.Item.RowId);
        }

        var topics = sheets.Sheet<TopicSelect>();
        var pre = sheets.Sheet<PreHandler>();
        var talk = sheets.Sheet<CustomTalk>();
        IEnumerable<uint> Shops(uint data, int depth = 0)
        {
            if (depth > 3) yield break;
            if (data is >= GilShopFirst and <= GilShopLast)
                yield return data;
            else if (data is >= TopicSelectFirst and <= TopicSelectLast && topics.TryGetRow(data, out var ts))
            {
                foreach (var s in ts.Shop)
                foreach (var x in Shops(s.RowId, depth + 1))
                    yield return x;
            }
            else if (data is >= PreHandlerFirst and <= PreHandlerLast && pre.TryGetRow(data, out var ph))
            {
                foreach (var x in Shops(ph.Target.RowId, depth + 1))
                    yield return x;
            }
            else if (data is >= CustomTalkFirst and <= CustomTalkLast && talk.TryGetRow(data, out var ct))
            {
                foreach (var s in ct.Script)
                    if (s.ScriptArg is >= GilShopFirst and <= GilShopLast)
                        yield return s.ScriptArg;
            }
        }

        // npc -> shops
        var npcShops = new Dictionary<uint, HashSet<uint>>();
        foreach (var npc in sheets.Sheet<ENpcBase>())
        foreach (var d in npc.ENpcData)
        foreach (var shop in Shops(d.RowId))
        {
            if (!shopItems.ContainsKey(shop)) continue;
            if (!npcShops.TryGetValue(npc.RowId, out var set))
                npcShops[npc.RowId] = set = new HashSet<uint>();
            set.Add(shop);
        }

        // npc -> where they stand (first Level row of type 8 with a map)
        var names = sheets.Sheet<ENpcResident>();
        var spots = new Dictionary<uint, VendorSpot>();
        foreach (var lv in sheets.Sheet<Level>())
        {
            if (lv.Type != 8 || !npcShops.ContainsKey(lv.Object.RowId) || spots.ContainsKey(lv.Object.RowId)) continue;
            if (lv.Map.ValueNullable is not { } m || !names.TryGetRow(lv.Object.RowId, out var n)) continue;
            var name = n.Singular.ExtractText();
            if (name.Length == 0) continue;
            spots[lv.Object.RowId] = new VendorSpot(char.ToUpperInvariant(name[0]) + name[1..],
                m.PlaceName.ValueNullable?.Name.ExtractText() ?? "", lv.Territory.RowId, m.RowId,
                LeveData.ToMapCoord(lv.X, m.OffsetX, m.SizeFactor), LeveData.ToMapCoord(lv.Z, m.OffsetY, m.SizeFactor));
        }

        var index = new Dictionary<uint, List<VendorSpot>>();
        var linked = npcShops.Values.SelectMany(s => s).ToHashSet();
        foreach (var (shop, items) in shopItems)
            if (!linked.Contains(shop))
                ShopWithoutNpc.UnionWith(items);
        foreach (var (npc, shops) in npcShops)
        {
            if (!spots.TryGetValue(npc, out var spot))
            {
                // Placed by the zone's layout files rather than the Level sheet: name only, no map flag.
                NpcWithoutSpot.UnionWith(shops.SelectMany(s => shopItems[s]));
                if (!names.TryGetRow(npc, out var nn) || nn.Singular.ExtractText() is not { Length: > 0 } nm)
                    continue;
                spot = new VendorSpot(char.ToUpperInvariant(nm[0]) + nm[1..], "", 0, 0, 0, 0);
            }
            foreach (var item in shops.SelectMany(s => shopItems[s]).Distinct())
            {
                if (!index.TryGetValue(item, out var list))
                    index[item] = list = new List<VendorSpot>();
                if (!list.Any(v => v.Npc == spot.Npc && v.Place == spot.Place))
                    list.Add(spot);
            }
        }
        // NPCs with a known location first, then by place.
        foreach (var list in index.Values)
            list.Sort((a, b) => a.HasLocation != b.HasLocation ? (a.HasLocation ? -1 : 1) : string.CompareOrdinal(a.Place, b.Place));
        return index;
    }
}
