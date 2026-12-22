using System;
using System.Collections.Generic;
using System.Linq;

namespace LeveMammet;

/// <summary>What the planner needs to know about the character. Plain values so it can be faked offline.</summary>
public sealed class PlayerSnapshot
{
    public required Func<uint, bool> IsDone { get; init; }

    /// <summary>Level of a crafter or gatherer (ClassJob row id).</summary>
    public required Func<uint, int> ClassLevel { get; init; }

    /// <summary>Highest combat class or job level (battle and company leves take any of them).</summary>
    public int CombatLevel { get; init; }

    /// <summary>The level cap: a class there gets no XP from leves.</summary>
    public int LevelCap { get; init; } = 100;

    /// <summary>The same character counting other items as in the bags (the turn-in plan adds retainers).</summary>
    public PlayerSnapshot WithItems(Func<uint, bool, int> count) => new()
    {
        IsDone = IsDone, ClassLevel = ClassLevel, CombatLevel = CombatLevel, LevelCap = LevelCap,
        GrandCompany = GrandCompany, IsUnlocked = IsUnlocked, ItemCount = count,
    };

    /// <summary>1 Maelstrom, 2 Twin Adder, 3 Immortal Flames, 0 none.</summary>
    public int GrandCompany { get; init; }

    /// <summary>Whether the leve's levemete is open to you (its "Leves of …" quest is done).</summary>
    public Func<uint, bool> IsUnlocked { get; init; } = _ => true;

    /// <summary>Not done, levemete unlocked, and your level is high enough.</summary>
    public bool CanTake(LeveInfo l) =>
        !IsDone(l.Id) && IsUnlocked(l.Id) && l.Level <= (l.ClassJobId == 0 ? CombatLevel : ClassLevel(l.ClassJobId));

    /// <summary>How many of an item you carry in your bags (not the Armoury Chest or saddlebag); second argument is HQ.</summary>
    public Func<uint, bool, int> ItemCount { get; init; } = (_, _) => 0;
}

public sealed class PhaseStatus
{
    public int Number { get; init; }
    public string Title { get; init; } = "";
    public string Unlocks { get; init; } = "";

    /// <summary>Allowances of work left in this phase, or −1 when it isn't known from game data (Payroll).</summary>
    public int Remaining { get; init; }

    /// <summary>Leves in this phase you can take right now (not done, level high enough, right GC).</summary>
    public int DoableNow { get; init; }

    /// <summary>What to work on inside the phase, e.g. "Culinarian".</summary>
    public string Focus { get; init; } = "";
    public int FocusDone { get; init; }
    public int FocusTotal { get; init; }

    /// <summary>Why the phase can't be worked on now, or a hint about it.</summary>
    public string Note { get; set; } = "";

    /// <summary>Unfinished leves in this phase whose levemete isn't open yet (story progress).</summary>
    public int Locked { get; set; }

    public bool Finished => Remaining == 0;
    public bool Workable => Remaining != 0 && DoableNow > 0;
}

/// <summary>
/// The six phases of the leve plan, recomputed from live completion.
/// Keep the rules here in step with the web plan.
/// </summary>
public static class Phases
{
    public const int UphillTarget = 150;   // Uphill Battle IV: unique battlecraft leves
    public const int GcTarget = 15;        // In the Red / Yellow / Black III: unique company leves per GC
    public const int LargeTarget = 10;     // With … in Hand VIII: ten (L) leves per class
    public const int PayrollAllowances = 1650;

    public static List<PhaseStatus> Compute(LeveData data, PlayerSnapshot p)
    {
        bool Doable(LeveInfo l) => p.CanTake(l);

        List<PhaseStatus> list =
        [
            Battle(data, p, Doable),
            Company(data, p, Doable),
            PerClass(3,"Every normal tradecraft leve on each crafter",
                "With … in Hand I–VII, Think Global, Lost in Localization", data, p, LeveData.Crafters, Doable),
            PerClass(4, "Every normal fieldcraft leve on Miner, Botanist and Fisher",
                "With Pick / Axe / Bait in Hand VII, In the Outfield", data, p, LeveData.Gatherers, Doable),
            Large(data, p, Doable),
            new PhaseStatus
            {
                Number = 6, Title = "Repeat the best gil leves until Payroll is done",
                Unlocks = "Who Wants to Be a Gillionaire?, On the Payroll VI", Remaining = -1, DoableNow = 1,
                Focus = "Gil leves", Note = "Leve Mammet can't see Payroll progress yet; about 1,650 allowances in the web plan.",
            },
        ];

        var crafterGatherer = LeveData.Crafters.Concat(LeveData.Gatherers).ToHashSet();
        AddLocked(list[0], data, p, data.Leves.Where(l => l.Kind == LeveKind.Battle));
        AddLocked(list[2], data, p, data.Leves.Where(l => l.Kind == LeveKind.Trade && !l.Large));
        AddLocked(list[3], data, p, data.Leves.Where(l => l.Kind == LeveKind.Field && !l.Large));
        AddLocked(list[4], data, p, data.Leves.Where(l => l.Large && crafterGatherer.Contains(l.ClassJobId)));
        return list;
    }

    /// <summary>Counts the phase's unfinished leves behind an unlock quest you haven't done, and says which.</summary>
    private static void AddLocked(PhaseStatus phase, LeveData data, PlayerSnapshot p, IEnumerable<LeveInfo> leves)
    {
        var locked = leves.Where(l => !p.IsDone(l.Id) && !p.IsUnlocked(l.Id)).ToList();
        phase.Locked = locked.Count;
        if (locked.Count == 0 || phase.Finished)
            return;
        var why = locked.GroupBy(l => l.UnlockQuest).Select(g =>
        {
            if (data.Hub(g.Key) is not { } h)
                return $"{g.Count()} are locked";
            var after = h.Requires.Length > 0 ? ", after " + string.Join(" and ", h.Requires.Select(r => $"\"{r.Name}\"")) : "";
            return $"{g.Count()} wait for \"{h.Name}\" ({h.ExpansionName}{after})";
        });
        phase.Note = (phase.Note.Length > 0 ? phase.Note + " " : "") + string.Join("; ", why) + ".";
    }

    /// <summary>The first phase with work you can do now, or Payroll when everything else is done or blocked.</summary>
    public static PhaseStatus Current(List<PhaseStatus> phases, int pinned = 0)
    {
        if (pinned is >= 1 and <= 6)
            return phases[pinned - 1];
        return phases.FirstOrDefault(s => s.Number < 6 && s.Workable) ?? phases[5];
    }

    /// <summary>
    /// Tradecraft (phase 3) works up from the lowest-level leves; the other phases start at the highest level.
    /// </summary>
    public static bool LowestFirst(PhaseStatus phase) => phase.Number == 3;

    /// <summary>
    /// Leves you can take now for a phase's focus, grouped by levemete in level order (see <see cref="LowestFirst"/>).
    /// Phase 6 needs prices from the scored plan, so it returns nothing yet.
    /// </summary>
    public static List<IGrouping<string, LeveInfo>> Candidates(LeveData data, PlayerSnapshot p, PhaseStatus phase)
    {
        bool Doable(LeveInfo l) => p.CanTake(l);
        IEnumerable<LeveInfo> list = phase.Number switch
        {
            1 => data.Leves.Where(l => l.Kind == LeveKind.Battle && !l.Large),
            2 => data.Leves.Where(l => l.Kind == LeveKind.Company && l.GrandCompany == p.GrandCompany),
            3 or 4 or 5 => data.Leves.Where(l => l.ClassJobId != 0 && data.ClassName(l.ClassJobId) == phase.Focus
                                                 && l.Large == (phase.Number == 5)),
            _ => [],
        };
        var doable = list.Where(Doable);
        return (LowestFirst(phase) ? doable.OrderBy(l => l.Level) : doable.OrderByDescending(l => l.Level))
            .GroupBy(l => $"{l.Levemete}, {l.Place} ({l.X:0.0}, {l.Y:0.0})")
            .ToList();
    }

    private static PhaseStatus Battle(LeveData data, PlayerSnapshot p, Func<LeveInfo, bool> doable)
    {
        var all = data.Leves.Where(l => l.Kind == LeveKind.Battle).ToList();
        var done = all.Count(l => p.IsDone(l.Id));
        var need = Math.Max(0, UphillTarget - done);
        var now = all.Count(l => !l.Large && doable(l));
        return new PhaseStatus
        {
            Number = 1, Title = "Unique battlecraft leves", Unlocks = "Uphill Battle IV",
            Remaining = need, DoableNow = need > 0 ? now : 0,
            Focus = "Battlecraft", FocusDone = Math.Min(done, UphillTarget), FocusTotal = UphillTarget,
            Note = need == 0 ? "Done." : now == 0 ? "No unfinished battlecraft leve at your combat level." :
                "Start with the normal Foundation leves (Lv 50–58), then Lv 40+ at Camp Dragonhead or Mor Dhona.",
        };
    }

    private static PhaseStatus Company(LeveData data, PlayerSnapshot p, Func<LeveInfo, bool> doable)
    {
        var doneBy = new int[4];
        foreach (var l in data.Leves.Where(l => l.Kind == LeveKind.Company && p.IsDone(l.Id)))
            doneBy[l.GrandCompany]++;
        var need = Enumerable.Range(1, 3).Sum(g => Math.Max(0, GcTarget - doneBy[g]));
        var gc = p.GrandCompany;
        var mine = gc is >= 1 and <= 3 && doneBy[gc] < GcTarget
            ? data.Leves.Count(l => l.Kind == LeveKind.Company && l.GrandCompany == gc && doable(l))
            : 0;
        var others = Enumerable.Range(1, 3).Where(g => g != gc && doneBy[g] < GcTarget).Select(g => LeveData.GcNames[g]).ToList();

        string note;
        if (need == 0) note = "Done.";
        else if (gc == 0) note = "Join a Grand Company to take company leves.";
        else if (doneBy[gc] >= GcTarget) note = $"Done for your GC. Switch to {string.Join(" or ", others)} for the rest.";
        else if (mine == 0) note = "No unfinished company leve at your combat level.";
        else note = $"{GcTarget - doneBy[gc]} more for your GC" + (others.Count > 0 ? $", then switch to {string.Join(" and ", others)}." : ".");

        return new PhaseStatus
        {
            Number = 2, Title = "Company leves, 15 unique per Grand Company", Unlocks = "In the Red / Yellow / Black I–III",
            Remaining = need, DoableNow = mine,
            Focus = gc is >= 1 and <= 3 ? LeveData.GcNames[gc] : "No Grand Company",
            FocusDone = gc is >= 1 and <= 3 ? Math.Min(doneBy[gc], GcTarget) : 0, FocusTotal = GcTarget,
            Note = note,
        };
    }

    /// <summary>Phases 3 and 4: every normal leve on each class, one class at a time.</summary>
    private static PhaseStatus PerClass(int number, string title, string unlocks, LeveData data, PlayerSnapshot p,
        uint[] classes, Func<LeveInfo, bool> doable)
    {
        var normals = data.Leves.Where(l => !l.Large && classes.Contains(l.ClassJobId)).ToList();
        var left = normals.Count(l => !p.IsDone(l.Id));
        var focus = classes.FirstOrDefault(c => normals.Any(l => l.ClassJobId == c && doable(l)));

        string note;
        if (left == 0) note = "Done.";
        else if (focus == 0)
        {
            // Only level-blocked leves here; story-locked ones get their own note (AddLocked).
            var lowest = normals.Where(l => !p.IsDone(l.Id) && p.IsUnlocked(l.Id)).MinBy(l => l.Level - p.ClassLevel(l.ClassJobId));
            note = lowest == null ? "" :
                $"Nothing at your current levels. Next: {data.ClassName(lowest.ClassJobId)} Lv {lowest.Level} ({data.ClassName(lowest.ClassJobId)} is {p.ClassLevel(lowest.ClassJobId)}).";
        }
        else
        {
            var blocked = normals.Count(l => l.ClassJobId == focus && !p.IsDone(l.Id) && p.IsUnlocked(l.Id) && !doable(l));
            note = blocked > 0 ? $"{blocked} more {data.ClassName(focus)} leves unlock as the class levels up." : "";
        }

        var cls = normals.Where(l => l.ClassJobId == focus).ToList();
        return new PhaseStatus
        {
            Number = number, Title = title, Unlocks = unlocks, Remaining = left,
            DoableNow = normals.Count(doable),
            Focus = focus == 0 ? "" : data.ClassName(focus),
            FocusDone = cls.Count(l => p.IsDone(l.Id)), FocusTotal = cls.Count,
            Note = note,
        };
    }

    private static PhaseStatus Large(LeveData data, PlayerSnapshot p, Func<LeveInfo, bool> doable)
    {
        var classes = LeveData.Crafters.Concat(LeveData.Gatherers).ToArray();
        var large = data.Leves.Where(l => l.Large && classes.Contains(l.ClassJobId)).ToList();
        int NeedFor(uint c) => Math.Max(0, LargeTarget - large.Count(l => l.ClassJobId == c && p.IsDone(l.Id)));
        var need = classes.Sum(NeedFor);
        var focus = classes.FirstOrDefault(c => NeedFor(c) > 0 && large.Any(l => l.ClassJobId == c && doable(l)));
        return new PhaseStatus
        {
            Number = 5, Title = "Ten (L) leves on each crafter and gatherer", Unlocks = "With … in Hand VIII on all 11 classes",
            Remaining = need * 10,
            DoableNow = large.Count(l => NeedFor(l.ClassJobId) > 0 && doable(l)),
            Focus = focus == 0 ? "" : data.ClassName(focus),
            FocusDone = focus == 0 ? 0 : LargeTarget - NeedFor(focus), FocusTotal = LargeTarget,
            Note = need == 0 ? "Done." : focus == 0 ? "No (L) leve at your current levels." : "Each costs 10 allowances. Pick the cheapest.",
        };
    }
}
