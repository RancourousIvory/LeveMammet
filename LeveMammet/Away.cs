using System;
using System.Collections.Generic;
using System.Linq;

namespace LeveMammet;

/// <summary>A stack of an item outside your bags: in a retainer or the saddlebag.</summary>
public sealed record AwayStack(uint Item, bool Hq, int Qty, string Where);

/// <summary>Items to take out of a retainer or the saddlebag before handing leves in.</summary>
public sealed record FetchLine(string Where, uint Item, string Name, bool Hq, int Qty);

/// <summary>
/// What your retainers and saddlebag hold, from Allagan Tools (it remembers each retainer from the last time you
/// opened it). The game only takes turn-ins from your bags, so these have to be fetched first. No game or Dalamud types
/// here, so the harness can feed it a saved bag.
/// </summary>
public sealed class AwayStock(IReadOnlyList<AwayStack> stacks)
{
    // CriticalCommonLib InventoryCategory values: 2 saddlebag, 3 premium saddlebag, 4 retainer bags.
    private const ulong SaddleBags = 2, PremiumSaddleBags = 3, RetainerBags = 4;
    private const ulong HqFlag = 1;

    public static readonly AwayStock None = new([]);

    public IReadOnlyList<AwayStack> Stacks => stacks;

    private readonly Dictionary<(uint, bool), int> totals = stacks.GroupBy(s => (s.Item, s.Hq)).ToDictionary(g => g.Key, g => g.Sum(s => s.Qty));

    public int Count(uint item, bool hq) => totals.GetValueOrDefault((item, hq));

    /// <summary>
    /// One character's or retainer's items from Allagan Tools' <c>GetCharacterItems</c> (InventoryItem.ToNumeric):
    /// [2] item id, [3] quantity, [6] flags (1 = HQ), [21] category. Only retainer bags and the saddlebag are kept: what
    /// a retainer wears or sells has to come back first.
    /// </summary>
    public static IEnumerable<AwayStack> FromAllagan(IEnumerable<ulong[]> items, string retainer, bool saddlebag, Func<uint, bool> wanted)
    {
        foreach (var it in items)
        {
            if (it.Length < 22 || it[2] == 0 || it[3] == 0 || !wanted((uint)it[2]))
                continue;
            var keep = saddlebag ? it[21] is SaddleBags or PremiumSaddleBags : it[21] == RetainerBags;
            if (keep)
                yield return new AwayStack((uint)it[2], (it[6] & HqFlag) != 0, (int)it[3], saddlebag ? "saddlebag" : retainer);
        }
    }
}
