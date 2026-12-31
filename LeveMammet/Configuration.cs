using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace LeveMammet;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    // Widget (small borderless window, like Island Mammet's reminder).
    public bool ShowWidget = true;
    public bool WidgetLocked = false;

    /// <summary>
    /// The widget has had its starting size once. Until v0.1.0.9 it stretched to fit its text, and that size was
    /// remembered, so it has to be replaced once; after that the size is whatever the player drags it to.
    /// </summary>
    public bool WidgetSized = false;
    public float WidgetOpacity { get; set; } = 0.6f;
    public bool HideInDuty = true;
    public bool HideInCombat = true;
    public bool HideInCutscene = true;

    /// <summary>Warn (amber) when the allowance cap of 100 is this many hours away or less.</summary>
    public int CapWarningHours { get; set; } = 24;

    public bool ShowServerInfoBar = true;

    /// <summary>0 = pick the phase automatically; 1–6 = always show that phase.</summary>
    public int PinnedPhase { get; set; } = 0;


    /// <summary>Allowances to plan per session, including leves already in the journal.</summary>
    public int BatchSize { get; set; } = 6;

    /// <summary>Leves that take several turn-ins: do them all for XP, or one for the achievement.</summary>
    public RepeatMode RepeatTurnIns = RepeatMode.MaxXp;
    public bool WidgetShowBatch = true;
    public bool WidgetShowShopping = true;


    // Teamcraft list import and Artisan crafting list (Crafting tab).
    /// <summary>0 = today's leves, 1 = one crafter, 2 = every crafter.</summary>
    public int CraftScope { get; set; } = 0;
    public uint CraftClass { get; set; } = LeveData.CUL;
    public bool CraftSubtractCarried = true;
    public bool CraftOnlyCraftIt = false;
    public bool CraftHqWithoutPlan = true;

    /// <summary>One crafter / every crafter: plan only as many new leves as you can take (journal leves come on top).</summary>
    public bool CraftLimitToAllowances = true;

    /// <summary>How many new leves to plan for; 0 = the allowances you have now.</summary>
    public int CraftLeveCount = 0;

    /// <summary>Artisan only: also craft every ingredient that has a recipe (Teamcraft works these out itself).</summary>
    public bool ArtisanIntermediates = true;

    /// <summary>
    /// Tradecraft order for today's leves and the capped crafting lists: 0 = level order (levemete by levemete, as
    /// before), 1 = retire held materials, lowest level first, 2 = retire held materials, fewest leves first.
    /// </summary>
    public int TradecraftOrder = 2;

    /// <summary>Item ids whose leves go before the others (Materials tab), and whether that's on.</summary>
    public List<uint> UseFirstItems { get; set; } = new();
    public bool UseFirstOn = true;

    /// <summary>Re-fetch stale market prices from Universalis in the background.</summary>
    public bool AutoRefreshPrices = true;

    /// <summary>Re-fetch an item's price when its last fetch is older than this many days...</summary>
    public double PriceMaxAgeDays = 3;

    /// <summary>...or this many hours for items in today's leves, the buy list and the gil list.</summary>
    public double PriceHotHours = 4;

    /// <summary>Market prices: the cheapest listing on this data center...</summary>
    public string DataCenter = "Aether";

    /// <summary>...and this world's own price beside it ("" to skip).</summary>
    public string HomeWorld = "Siren";

    /// <summary>Count unfinished (L) leves as still to do, so materials only they use aren't called "no longer used".</summary>
    public bool CountLargeLeves = true;

    /// <summary>Keep the inks, blank rolls and materials your orchestrion rolls take (from Music Mammet) out of leves.</summary>
    public bool CountRollNeeds = true;

    /// <summary>Add a "Leve material:" line to item tooltips.</summary>
    public bool MaterialTooltip = true;

    /// <summary>Offer "Update Allagan Tools list", which unloads Allagan Tools for a moment and edits its config.</summary>
    public bool AllaganListSync = false;

    /// <summary>Where ItemDetail's text was found last time (string array index), or -1.</summary>
    public int TooltipArray = -1;

    /// <summary>Leves skipped by hand (right-click), until the given time (UTC; the next allowance tick).</summary>
    public Dictionary<uint, DateTime> Skipped { get; set; } = new();

    /// <summary>Retainer id → name, learned when the game has the list (after a summoning bell), for the turn-in plan.</summary>
    public Dictionary<ulong, string> RetainerNames { get; set; } = new();

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
