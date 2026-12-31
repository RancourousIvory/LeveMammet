using System;
using System.Collections.Generic;
using System.Linq;

namespace LeveMammet;

/// <summary>The two Artisan calls used here (Artisan.*, checked against its source and 5.0.5.0).</summary>
public interface IArtisanLists
{
    /// <summary>GetLists: every crafting list, id → name.</summary>
    Dictionary<int, string> Lists();
    /// <summary>ImportList: adds a list in Artisan's export format and returns its new id.</summary>
    int Import(string json);
}

/// <summary>
/// Makes a crafting list in Artisan through its own IPC, from the same text the Today tab copies for an import by hand.
/// Artisan's lists are never changed or removed: a changed plan makes another list, with a number after the name.
/// </summary>
public sealed class ArtisanLists(IArtisanLists artisan)
{
    public sealed record Result(bool Ok, string Message);

    // Artisan doesn't say what is in a list, so a second click is recognised by what was sent last.
    private string lastSent = "";
    private int lastId;

    public Result Send(ArtisanPlan plan, string name, bool skipIfEnough)
    {
        if (plan.IsEmpty)
            return new(true, "Nothing to craft, so no list was made.");
        try
        {
            var lists = artisan.Lists();
            var wanted = plan.ToJson(name, skipIfEnough);
            if (wanted == lastSent && lists.TryGetValue(lastId, out var there))
                return new(true, $"\"{there}\" in Artisan already has these crafts.");

            var free = name;
            for (var n = 2; lists.ContainsValue(free); n++)
                free = $"{name} {n}";
            var id = artisan.Import(plan.ToJson(free, skipIfEnough));
            if (!artisan.Lists().ContainsKey(id))
                return new(false, "Artisan didn't make the list.");
            (lastSent, lastId) = (wanted, id);
            return new(true, $"Made \"{free}\" in Artisan: {plan.ToCraft.Count()} recipes, {plan.Crafts} crafts.");
        }
        catch (Exception e)
        {
            // Not installed, turned off, or a version without these calls.
            return new(false, $"Artisan didn't take the list ({e.GetType().Name}). Is it installed, turned on and up to date?");
        }
    }
}
