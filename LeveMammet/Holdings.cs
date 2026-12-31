using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Ipc;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace LeveMammet;

/// <summary>How many of an item you hold, by place.</summary>
public sealed record Holding(int Bags, int Saddlebag, int Retainers)
{
    public static readonly Holding None = new(0, 0, 0);
    public int Total => Bags + Saddlebag + Retainers;
}

/// <summary>
/// Item counts across bags, saddlebag and retainers, from Allagan Tools' IPC (it remembers every retainer's
/// inventory), the same calls Music Mammet uses. Without Allagan Tools, only bags and the saddlebag (once
/// opened this session) are counted. Counts for the items <see cref="Watch"/> is given are refreshed a few per
/// frame, every minute; <see cref="Get"/> refreshes a single item on the spot when it's stale (tooltips).
/// </summary>
public sealed unsafe class Holdings
{
    // Allagan Tools InventoryCategory values.
    private static readonly uint[] BagCategories = [1, 13];  // 13: the crystal inventory
    private static readonly uint[] SaddleCategories = [2, 3];
    private static readonly uint[] RetainerCategories = [4];
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(60);
    private const int PerFrame = 60;
    /// <summary>Stop a frame's batch early past this: each item is three Allagan Tools calls, each of which walks
    /// every inventory it knows, so a fixed count alone can cost tens of milliseconds on a big account.</summary>
    private const double FrameBudgetMs = 2.0;

    private readonly Dictionary<uint, (DateTime At, Holding Holding)> counts = new();
    private readonly Queue<uint> queue = new();
    private uint[] watched = [];
    private DateTime passStarted = DateTime.MinValue;

    /// <summary>"Allagan Tools" or "game (bags and saddlebag only)".</summary>
    public string Source { get; private set; } = "";

    /// <summary>Bumped after each full pass over the watched items.</summary>
    public int Pass { get; private set; }

    /// <summary>No passes while Allagan Tools is unloaded for a moment (its counts would read as bags only).</summary>
    public bool Paused { get; set; }

    /// <summary>
    /// Bumped after a pass only when some watched count changed (or the watch list did), so scoring and the material
    /// order rebuild when what you hold changes, not every minute.
    /// </summary>
    public int Version { get; private set; }
    private bool changedThisPass;

    /// <summary>Another character: forget every count, so theirs are never shown or used as this one's.</summary>
    public void Reset()
    {
        counts.Clear();
        away = null;
        queue.Clear();
        passStarted = DateTime.MinValue;
        Pass = 0;
        changedThisPass = true;
    }

    public void Watch(IEnumerable<uint> items)
    {
        var next = items.Distinct().ToArray();
        if (!next.AsSpan().SequenceEqual(watched))
        {
            changedThisPass = true;
            passStarted = DateTime.MinValue; // count new items now, not at the next minute
        }
        watched = next;
    }

    /// <summary>Counts held of the watched items, as of the latest pass.</summary>
    public Dictionary<uint, int> Totals() =>
        watched.ToDictionary(i => i, i => counts.TryGetValue(i, out var c) ? c.Holding.Total : 0);

    /// <summary>Whether every one of these has been counted.</summary>
    public bool Counted(IEnumerable<uint> items) => items.All(counts.ContainsKey);

    public Holding Get(uint item)
    {
        var now = DateTime.UtcNow;
        if (counts.TryGetValue(item, out var c) && now - c.At < Fresh)
            return c.Holding;
        var h = Read(item, Allagan());
        counts[item] = (now, h);
        return h;
    }

    /// <summary>Call every frame: refreshes up to <see cref="PerFrame"/> watched items.</summary>
    public void Tick()
    {
        if (Paused)
            return;
        var now = DateTime.UtcNow;
        if (queue.Count == 0)
        {
            if (now - passStarted < Fresh || watched.Length == 0)
                return;
            passStarted = now;
            foreach (var i in watched)
                queue.Enqueue(i);
        }
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var allagan = Allagan();  // once per frame, not once per item
        for (var n = 0; n < PerFrame && queue.Count > 0 && System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds < FrameBudgetMs; n++)
        {
            var item = queue.Dequeue();
            var h = Read(item, allagan);
            if (!counts.TryGetValue(item, out var old) || old.Holding != h)
                changedThisPass = true;
            counts[item] = (now, h);
        }
        if (queue.Count == 0)
        {
            Pass++;
            if (changedThisPass)
                Version++;
            changedThisPass = false;
        }
    }

    /// <summary>The per-frame part of an Allagan Tools read: is it up, and which ids are your retainers. Null without it.</summary>
    private sealed record AllaganContext(HashSet<ulong> Retainers, ulong Me);

    // Kept rather than looked up for every item: a subscriber is only a name, so it stays good when Allagan Tools reloads.
    private readonly ICallGateSubscriber<bool> isInitialized =
        Plugin.PluginInterface.GetIpcSubscriber<bool>("AllaganTools.IsInitialized");
    private readonly ICallGateSubscriber<bool, HashSet<ulong>> ownedByActive =
        Plugin.PluginInterface.GetIpcSubscriber<bool, HashSet<ulong>>("AllaganTools.GetCharactersOwnedByActive");
    private readonly ICallGateSubscriber<uint, bool, uint[], bool, Dictionary<ulong, uint>> countsByCharacter =
        Plugin.PluginInterface.GetIpcSubscriber<uint, bool, uint[], bool, Dictionary<ulong, uint>>("AllaganTools.GetItemCountsByCharacter");

    private AllaganContext? Allagan()
    {
        // A missing plugin makes every call throw, so don't ask again each frame.
        if (DateTime.UtcNow < askAgain)
            return null;
        try
        {
            if (!isInitialized.InvokeFunc())
                return null;
            return new AllaganContext(ownedByActive.InvokeFunc(false), Plugin.PlayerState.ContentId);
        }
        catch (Exception e)
        {
            NotAvailable(e);
            return null;
        }
    }

    private DateTime askAgain = DateTime.MinValue;

    private readonly ICallGateSubscriber<ulong, HashSet<ulong[]>> characterItems =
        Plugin.PluginInterface.GetIpcSubscriber<ulong, HashSet<ulong[]>>("AllaganTools.GetCharacterItems");
    private (DateTime At, AwayStock Stock)? away;

    /// <summary>
    /// Leve turn-in items in your retainers' bags and your saddlebag, as Allagan Tools last saw them; null without
    /// Allagan Tools. Asked at most every 10 seconds: one call per retainer, each listing everything it holds.
    /// </summary>
    public AwayStock? Away(Func<uint, bool> wanted, IReadOnlyDictionary<ulong, string> retainerNames)
    {
        if (away is { } a && DateTime.UtcNow - a.At < TimeSpan.FromSeconds(10))
            return a.Stock;
        if (Paused || Allagan() is not { } ctx)
            return null;
        try
        {
            var stacks = AwayStock.FromAllagan(characterItems.InvokeFunc(ctx.Me), "", true, wanted).ToList();
            foreach (var id in ctx.Retainers)
                stacks.AddRange(AwayStock.FromAllagan(characterItems.InvokeFunc(id),
                    "retainer " + retainerNames.GetValueOrDefault(id, $"#{id % 10000}"), false, wanted));
            var stock = new AwayStock(stacks);
            away = (DateTime.UtcNow, stock);
            return stock;
        }
        catch (Exception e)
        {
            NotAvailable(e);
            return null;
        }
    }

    private void NotAvailable(Exception e)
    {
        if (Source != "game")
            Plugin.Log.Information($"Leve Mammet: Allagan Tools not available ({e.GetType().Name}); counting bags and saddlebag only");
        Source = "game";
        askAgain = DateTime.UtcNow.AddSeconds(5);
    }

    private Holding Read(uint item, AllaganContext? allagan) => (allagan == null ? null : FromAllagan(item, allagan)) ?? FromGame(item);

    private Holding? FromAllagan(uint item, AllaganContext ctx)
    {
        try
        {
            int Mine(uint[] categories) =>
                (int)countsByCharacter.InvokeFunc(item, true, categories, false).GetValueOrDefault(ctx.Me);
            var retainers = 0;
            foreach (var (owner, count) in countsByCharacter.InvokeFunc(item, false, RetainerCategories, false))
                if (ctx.Retainers.Contains(owner))
                    retainers += (int)count;
            Source = "Allagan Tools";
            return new Holding(Mine(BagCategories), Mine(SaddleCategories), retainers);
        }
        catch (Exception e)
        {
            NotAvailable(e);
            return null;
        }
    }

    private static Holding FromGame(uint item)
    {
        var inv = InventoryManager.Instance();
        if (inv == null)
            return Holding.None;
        int Count(params InventoryType[] types)
        {
            var n = 0;
            foreach (var t in types)
            {
                var c = inv->GetInventoryContainer(t);
                if (c == null || !c->IsLoaded)
                    continue;
                for (var i = 0; i < c->Size; i++)
                {
                    var slot = c->GetInventorySlot(i);
                    if (slot != null && slot->ItemId == item)
                        n += (int)slot->Quantity;
                }
            }
            return n;
        }
        return new Holding(
            Count(InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4, InventoryType.Crystals),
            Count(InventoryType.SaddleBag1, InventoryType.SaddleBag2, InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2),
            0);
    }
}
