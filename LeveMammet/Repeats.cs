using System;

namespace LeveMammet;

/// <summary>What repeat turn-ins are for: as much XP as a leve can give, or only its achievement credit.</summary>
public enum RepeatMode { MaxXp = 0, AchievementOnly = 1 }

/// <summary>
/// How many turn-ins each leve should get. Today's leves, the turn-in plan, the crafting lists, the buy list, the
/// material order and the scorer all ask here. What a leve allows comes from the CraftLeve sheet's Repeats: 1 or 3
/// turn-ins, 6 on some (L) leves.
/// </summary>
public sealed class RepeatRule(RepeatMode mode, PlanFile plan, Func<uint, int> classLevel, int levelCap)
{
    public RepeatMode Mode => mode;

    /// <summary>
    /// The number the choice fixes, or null when gil decides: for max XP at the level cap, where more turn-ins give no
    /// XP and are only worth making when they pay.
    /// </summary>
    public static int? Fixed(RepeatMode mode, LeveInfo l, int classLevel, int levelCap) =>
        mode == RepeatMode.AchievementOnly ? 1 : classLevel < levelCap ? l.Repeats + 1 : null;

    /// <summary>Turn-ins to aim for, making the items if need be.</summary>
    public int Wanted(LeveInfo l) => Fixed(mode, l, classLevel(l.ClassJobId), levelCap) ?? 1 + (plan[l.Id]?.ExtraTurnIns ?? 0);

    /// <summary>The most turn-ins to hand in of items you already hold.</summary>
    public int Limit(LeveInfo l) => mode == RepeatMode.AchievementOnly ? 1 : l.Repeats + 1;

    /// <summary>For credit alone the quality doesn't matter, so NQ goes first and HQ is kept for other leves.</summary>
    public bool NqFirst => mode == RepeatMode.AchievementOnly;

    /// <summary>Whether missing turn-ins are planned in HQ.</summary>
    public bool Hq(LeveInfo l) => plan[l.Id] is not { Mode: "NQ" };
}
