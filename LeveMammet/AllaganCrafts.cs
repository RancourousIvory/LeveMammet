using System;
using System.Collections.Generic;
using System.Linq;

namespace LeveMammet;

/// <summary>The three Allagan Tools craft list calls used here (AllaganTools.*, checked against its 1.15.1.1 source).</summary>
public interface IAllaganCraftLists
{
    /// <summary>False when Allagan Tools isn't loaded or is still starting.</summary>
    bool Ready();
    /// <summary>GetCraftLists: every craft list, key → name.</summary>
    Dictionary<string, string> Lists();
    /// <summary>GetCraftItems: the items a list makes and how many are left to craft (not their ingredients).</summary>
    Dictionary<uint, uint> Items(string key);
    /// <summary>AddNewCraftList: makes a list and returns its key. A name already in use gets a number after it.</summary>
    string Add(string name, Dictionary<uint, uint> items);
}

/// <summary>
/// Sends a crafting list's turn-in items to Allagan Tools as a new craft list. Unlike <see cref="AllaganSync"/> this
/// uses Allagan Tools' own IPC, so nothing is unloaded and no file is edited.
/// Allagan Tools reads each amount as still to craft: it doesn't take off finished ones you hold, and counts down as
/// you craft. So only the missing ones are sent. It works out the ingredients itself. The call has no HQ option.
/// Its lists are never changed or removed: a changed plan makes another list.
/// </summary>
public static class AllaganCrafts
{
    public sealed record Result(bool Ok, string Message);

    public static Dictionary<uint, uint> Items(CraftPlan plan) =>
        plan.ToMake.GroupBy(l => l.Recipe.ItemId).ToDictionary(g => g.Key, g => (uint)g.Sum(l => l.ToMake));

    public static Result Send(IAllaganCraftLists allagan, CraftPlan plan, string name)
    {
        var items = Items(plan);
        if (items.Count == 0)
            return new(true, "Nothing to craft, so no list was made.");
        try
        {
            if (!allagan.Ready())
                return new(false, "Allagan Tools isn't ready. Try again once it has loaded.");
            // A second click would only make a copy ("... 2"), so look for today's list with the same amounts left.
            foreach (var (key, existing) in allagan.Lists())
                if (IsNamed(existing, name) && Same(allagan.Items(key), items))
                    return new(true, $"\"{existing}\" in Allagan Tools already has these items.");

            var made = allagan.Add(name, new Dictionary<uint, uint>(items));
            if (string.IsNullOrEmpty(made) || !allagan.Lists().TryGetValue(made, out var madeName))
                return new(false, "Allagan Tools didn't make the list.");
            if (!Same(allagan.Items(made), items))
                return new(false, $"Allagan Tools made \"{madeName}\", but its items don't match. Check it before crafting.");
            var hq = plan.ToMake.Count(l => l.Hq);
            return new(true, $"Made \"{madeName}\" in Allagan Tools: {items.Count} {(items.Count == 1 ? "item" : "items")}, " +
                             $"{items.Values.Sum(v => (long)v)} to craft." +
                             (hq > 0 ? $" {hq} should be HQ, which the list can't say." : ""));
        }
        catch (Exception e)
        {
            // Not installed, turned off, or a version whose calls have changed.
            return new(false, $"Allagan Tools isn't answering ({e.GetType().Name}). Is it installed and turned on?");
        }
    }

    /// <summary>The name itself, or the name with the number Allagan Tools adds to a repeat.</summary>
    private static bool IsNamed(string existing, string name) =>
        existing == name || (existing.StartsWith(name + " ", StringComparison.Ordinal) && int.TryParse(existing[(name.Length + 1)..], out _));

    /// <summary>Same items and amounts. Finished items can stay on a list with 0 left, so those don't count.</summary>
    private static bool Same(Dictionary<uint, uint> a, Dictionary<uint, uint> b)
    {
        var left = a.Where(kv => kv.Value > 0).ToList();
        return left.Count == b.Count && left.All(kv => b.TryGetValue(kv.Key, out var n) && n == kv.Value);
    }
}
