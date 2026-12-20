using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace LeveMammet;

/// <summary>
/// Read-only snapshot of the character's leve state, refreshed about once a second.
/// Everything comes from QuestManager and PlayerState; nothing is sent to the server.
/// </summary>
public sealed unsafe class GameState
{
    public const int AllowanceCap = 100;
    public const int AllowancesPerTick = 3;

    public bool Valid { get; private set; }
    public ulong ContentId { get; private set; }
    public DateTime ReadUtc { get; private set; }

    public int Allowances { get; private set; }

    /// <summary>When the next +3 allowances arrive (UTC).</summary>
    public DateTime NextTickUtc { get; private set; }

    /// <summary>The raw value QuestManager returned, kept for the checks tab.</summary>
    public long RawNextTick { get; private set; }

    /// <summary>True when the game's timestamp looked wrong and the 00:00 / 12:00 UTC fallback was used.</summary>
    public bool TickIsFallback { get; private set; }

    public HashSet<uint> Done { get; } = new();

    /// <summary>Leves that turned done while the plugin was watching, with when (UTC).</summary>
    public List<(uint Id, DateTime At)> Finished { get; } = new();

    /// <summary>Leve ids currently in the journal (accepted, not yet turned in).</summary>
    public List<uint> Journal { get; } = new();

    /// <summary>"Leves of …" unlock quests completed, and those whose story prerequisites are done.</summary>
    public HashSet<uint> HubsDone { get; } = new();
    public HashSet<uint> HubsAvailable { get; } = new();

    public int GrandCompany { get; private set; }
    public int CombatLevel { get; private set; }
    public Dictionary<uint, int> ClassLevels { get; } = new();

    /// <summary>The level cap of the expansions this character owns.</summary>
    public int LevelCap { get; private set; } = 100;

    /// <summary>What's in the four bags, per item and quality (HQ is a flag on the slot, not another item id).</summary>
    private readonly Dictionary<(uint Item, bool Hq), int> bags = new();
    private readonly HashSet<uint> armoury = new();
    private readonly HashSet<uint> saddlebag = new();

    private static readonly InventoryType[] BagTypes =
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];
    private static readonly InventoryType[] ArmouryTypes =
    [
        InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
        InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar,
        InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
    ];
    private static readonly InventoryType[] SaddlebagTypes =
        [InventoryType.SaddleBag1, InventoryType.SaddleBag2, InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2];

    /// <summary>Goes up when the done set, levels, Grand Company or open hubs change: everything the phases depend on.</summary>
    public int Version { get; private set; }

    /// <summary>Raised when the done set changes (a leve was finished, or the first read after login).</summary>
    public event Action? DoneChanged;

    /// <summary>Logged out: nothing here describes a character any more.</summary>
    public void Reset() => Valid = false;

    public void Read(LeveData data, DateTime nowUtc)
    {
        var qm = QuestManager.Instance();
        var ps = PlayerState.Instance();
        if (qm == null || ps == null || ps->ContentId == 0)
        {
            Valid = false;
            return;
        }

        // Another character: start over, so their leves don't show up as "just finished".
        if (ps->ContentId != ContentId)
        {
            ContentId = ps->ContentId;
            Done.Clear();
            Finished.Clear();
            Valid = false;
        }

        Allowances = qm->NumLeveAllowances;

        RawNextTick = QuestManager.GetNextLeveAllowancesUnixTimestamp();
        var tick = RawNextTick > 0 ? DateTimeOffset.FromUnixTimeSeconds(RawNextTick).UtcDateTime : DateTime.MinValue;
        TickIsFallback = tick <= nowUtc.AddMinutes(-1) || tick > nowUtc.AddHours(12.1);
        NextTickUtc = TickIsFallback ? FallbackTick(nowUtc) : tick;

        var changed = !Valid;
        foreach (var l in data.Leves)
        {
            var done = qm->IsLevequestComplete((ushort)l.Id);
            if (done ? Done.Add(l.Id) : Done.Remove(l.Id))
            {
                changed = true;
                if (done && Valid)
                    Finished.Add((l.Id, nowUtc));
            }
        }

        var hubsBefore = HubsDone.Count;
        HubsDone.Clear();
        HubsAvailable.Clear();
        foreach (var h in data.Hubs)
        {
            if (QuestDone(h.QuestId))
                HubsDone.Add(h.QuestId);
            else if (h.Requires.All(r => QuestDone(r.Id)))
                HubsAvailable.Add(h.QuestId);
        }
        if (HubsDone.Count != hubsBefore)
            changed = true; // a new hub opened: the exported locked list changes too

        Journal.Clear();
        foreach (var w in qm->LeveQuests)
            if (w.LeveId != 0)
                Journal.Add(w.LeveId);

        var before = (GrandCompany, CombatLevel);
        var levelled = false;
        GrandCompany = ps->GrandCompany;
        var levels = ps->ClassJobLevels.ToArray();
        int Level(uint cj) =>
            data.ExpArrayIndex.TryGetValue(cj, out var i) && i >= 0 && i < levels.Length ? levels[i] : 0;
        foreach (var cj in LeveData.Crafters.Concat(LeveData.Gatherers))
        {
            var level = Level(cj);
            levelled |= ClassLevels.GetValueOrDefault(cj, -1) != level;
            ClassLevels[cj] = level;
        }
        LevelCap = ps->MaxLevel > 0 ? ps->MaxLevel : 100;
        ReadItems();
        CombatLevel = data.CombatClassJobs.Select(Level).DefaultIfEmpty(0).Max();

        Valid = true;
        ReadUtc = nowUtc;
        if (changed || levelled || before != (GrandCompany, CombatLevel))
            Version++;
        if (changed)
            DoneChanged?.Invoke();
    }

    /// <summary>Reads the live inventory containers, so a count is right as soon as an item is crafted or handed in.</summary>
    private void ReadItems()
    {
        bags.Clear();
        armoury.Clear();
        saddlebag.Clear();
        var im = InventoryManager.Instance();
        if (im == null)
            return;
        Each(BagTypes, (item, hq, qty) => bags[(item, hq)] = bags.GetValueOrDefault((item, hq)) + qty);
        Each(ArmouryTypes, (item, _, _) => armoury.Add(item));
        Each(SaddlebagTypes, (item, _, _) => saddlebag.Add(item)); // only loaded once it's been opened

        void Each(InventoryType[] types, Action<uint, bool, int> add)
        {
            foreach (var t in types)
            {
                var c = im->GetInventoryContainer(t);
                if (c == null || !c->IsLoaded)
                    continue;
                for (var i = 0; i < c->Size; i++)
                {
                    var slot = c->GetInventorySlot(i);
                    // Collectables can't be handed in for a leve.
                    if (slot != null && slot->ItemId != 0 && !slot->IsCollectable())
                        add(slot->ItemId, slot->IsHighQuality(), (int)slot->Quantity);
                }
            }
        }
    }

    /// <summary>"Armoury Chest" or "saddlebag" when the item is there, else "".</summary>
    public string Elsewhere(uint item) => armoury.Contains(item) ? "Armoury Chest" : saddlebag.Contains(item) ? "saddlebag" : "";

    /// <summary>Quest sheet rows are 65536 + the id the game's quest flags use.</summary>
    public static bool QuestDone(uint questRow) => QuestManager.IsQuestComplete((ushort)(questRow & 0xFFFF));

    /// <summary>Unlocked when its levemete needs no quest, or the quest is done.</summary>
    public bool IsUnlocked(LeveInfo l) => l.UnlockQuest == 0 || HubsDone.Contains(l.UnlockQuest);

    public PlayerSnapshot Snapshot(LeveData data) => new()
    {
        IsUnlocked = id => !data.ById.TryGetValue(id, out var l) || IsUnlocked(l),
        IsDone = Done.Contains,
        ClassLevel = cj => ClassLevels.GetValueOrDefault(cj),
        CombatLevel = CombatLevel,
        GrandCompany = GrandCompany,
        LevelCap = LevelCap,
        ItemCount = (id, hq) => bags.GetValueOrDefault((id, hq)),
    };

    /// <summary>Leves finished since the last allowance tick.</summary>
    public int FinishedSinceTick() => Finished.Count(f => f.At >= NextTickUtc.AddHours(-12));

    /// <summary>Allowances arrive at 00:00 and 12:00 UTC.</summary>
    public static DateTime FallbackTick(DateTime nowUtc)
    {
        var half = nowUtc.Date.AddHours(nowUtc.Hour < 12 ? 12 : 24);
        return half;
    }

    /// <summary>When the allowance count will reach the cap if none are spent (null if already capped).</summary>
    public DateTime? CapAtUtc()
    {
        if (Allowances >= AllowanceCap)
            return null;
        var ticks = (AllowanceCap - Allowances + AllowancesPerTick - 1) / AllowancesPerTick;
        return NextTickUtc.AddHours(12 * (ticks - 1));
    }
}
