using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LeveMammet;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IDtrBar DtrBar { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;

    private const string Command = "/leve";

    public Configuration Config { get; }
    public LeveData Data { get; private set; }
    public GameState State { get; } = new();
    public PlanFile Plan { get; } = new();

    private RecipeData? recipes;

    /// <summary>The Recipe sheet, loaded the first time a crafting list is built.</summary>
    public RecipeData Recipes => recipes ??= new RecipeData(new DalamudSheets(DataManager));

    /// <summary>Today's batch from the latest read (null until logged in).</summary>
    public Batch? Batch { get; private set; }

    /// <summary>The six plan phases from the latest read (empty until logged in).</summary>
    public List<PhaseStatus> Phases { get; private set; } = new();
    public PhaseStatus? Current { get; private set; }

    /// <summary>What you hold, from Allagan Tools (bags, saddlebag, retainers).</summary>
    public Holdings Holdings { get; } = new();
    /// <summary>Market prices from Universalis, kept fresh in the background.</summary>
    public MarketMammet Prices { get; }

    /// <summary>Who sells what for gil (built in the background at start; null until ready).</summary>
    public VendorIndex? Vendors { get; private set; }

    /// <summary>Item id → NPC vendor price, for items in any gil shop (null until read).</summary>
    private Dictionary<uint, int>? vendorPrices;

    /// <summary>What a scoring depends on besides the prices; leves are scored again when this changes.</summary>
    private readonly record struct ScoreKey(string DataCenter, string HomeWorld, bool Valid, int HubsDone, long HubSum,
        int CrafterLevels, int HoldingsVersion, bool Counted, RepeatMode Repeat, int RollsVersion);

    private ScoreKey scoredFor;
    private bool refreshNow;

    /// <summary>Where-used index for unfinished tradecraft leves (null until logged in).</summary>
    public MaterialIndex? Materials { get; private set; }

    public AllaganSync Allagan { get; } = new();

    private readonly AllaganCraftIpc allaganCrafts = new();

    /// <summary>Makes an Allagan Tools craft list of the items today's tradecraft leves still need (Today tab).</summary>
    public AllaganCrafts.Result SendTodayToAllagan()
    {
        if (Allagan.Busy)
            return new(false, "Allagan Tools is reloading. Try again in a moment.");
        var result = AllaganCrafts.Send(allaganCrafts, BuildCraftPlan(0, Config.CraftClass), $"Leve Mammet: today {DateTime.Now:MMM d}");
        if (!result.Ok)
            Log.Warning($"Leve Mammet: craft list: {result.Message}");
        return result;
    }

    private readonly ArtisanLists artisanLists = new(new ArtisanIpc());

    /// <summary>Makes an Artisan list of today's tradecraft turn-ins and the prerequisites the plan crafts (widget).</summary>
    public ArtisanLists.Result SendTodayToArtisan()
    {
        var result = artisanLists.Send(BuildArtisanPlan(0, Config.CraftClass, intermediates: true),
            $"Leve Mammet: today {DateTime.Now:MMM d} + prerequisites", skipIfEnough: !Config.CraftSubtractCarried);
        if (!result.Ok)
            Log.Warning($"Leve Mammet: Artisan list: {result.Message}");
        return result;
    }

    private HashSet<uint>? submarineMaterials;

    /// <summary>Items that go into submersible parts, all the way down: never on the retired list.</summary>
    public HashSet<uint> SubmarineMaterials => submarineMaterials ??= AllaganFilter.SubmarineMaterials(new DalamudSheets(DataManager), Recipes);

    /// <summary>Dawntrail's top foods and what they're cooked from: never on the retired list.</summary>
    public HashSet<uint> FoodMaterials => foodMaterials ??= AllaganFilter.FoodMaterials(Recipes);
    private HashSet<uint>? foodMaterials;

    /// <summary>Never on the retired list: submersible materials, top foods, and draughts and other medicine.</summary>
    private HashSet<uint> KeepItems => keepItems ??= SubmarineMaterials.Concat(FoodMaterials)
        .Concat(AllaganFilter.NeverList(new DalamudSheets(DataManager))).ToHashSet();
    private HashSet<uint>? keepItems;

    /// <summary>Retired held items kept off the list because submersibles or top foods use them.</summary>
    public (int Submarine, int Food) KeptCounts()
    {
        if (Materials is not { } idx || Holdings.Pass == 0)
            return (0, 0);
        var held = Holdings.Totals();
        var all = AllaganFilter.Retired(idx, i => held.GetValueOrDefault(i), new HashSet<uint>(), Recipes.Name);
        return (all.Count(r => SubmarineMaterials.Contains(r.ItemId)), all.Count(r => FoodMaterials.Contains(r.ItemId)));
    }

    private readonly MusicIpc music = new();
    private int rollsVersion;
    private int rollsBuiltFor = -1;
    private bool rollsPending;
    private HashSet<uint> rollItems = new();

    /// <summary>What the rolls you hold copies for take: leves leave it alone (Music Mammet; none without it).</summary>
    public RollStock Rolls { get; private set; } = RollStock.None;

    /// <summary>What every roll you haven't learned takes: never called "no longer used".</summary>
    public RollStock EveryRoll { get; private set; } = RollStock.None;

    /// <summary>Music Mammet is there and has counted your faded copies.</summary>
    public bool MusicKnown => music.Known;

    public bool RollsNeed(uint item) => EveryRoll.Needed.ContainsKey(item) || Rolls.Needed.ContainsKey(item);

    /// <summary>Follows the roll needs setting right away.</summary>
    public void RollNeedsChanged()
    {
        rollsPending = true;
        lastRead = DateTime.MinValue;
    }

    /// <summary>Works out what to set aside again when Music Mammet's answer, what you hold or the setting changes.</summary>
    private void UpdateRolls(DateTime now)
    {
        if (music.Poll(now))
        {
            rollsPending = true;
            var tops = music.EveryRoll.Keys.Concat(music.HeldCopies.Keys).ToHashSet();
            var items = CraftCoster.TreeItems(Recipes, tops);
            items.UnionWith(tops);
            if (!items.SetEquals(rollItems))
            {
                rollItems = items;
                WatchItems();
            }
        }
        if (!rollsPending && rollsBuiltFor == Holdings.Version)
            return;
        var on = Config.CountRollNeeds && music.Known;
        // Until the inks are counted they'd all look missing, and their materials would be set aside for nothing.
        if (on && (vendorPrices == null || Holdings.Pass == 0 || !Holdings.Counted(rollItems)))
            return;
        rollsPending = false;
        rollsBuiltFor = Holdings.Version;
        var held = on ? Holdings.Totals() : new Dictionary<uint, int>();
        RollStock Build(IReadOnlyDictionary<uint, int> wanted) => !on ? RollStock.None
            : RollStock.Build(Recipes, wanted, i => held.GetValueOrDefault(i), vendorPrices!.ContainsKey, c => State.ClassLevels.GetValueOrDefault(c));
        var rolls = Build(music.HeldCopies);
        EveryRoll = Build(music.EveryRoll);
        if (rolls.SameAs(Rolls))
            return;
        Rolls = rolls;
        rollsVersion++;
        orderBuiltFor = -1;
    }

    /// <summary>What you hold of every watched item, less what your orchestrion rolls take.</summary>
    private Dictionary<uint, int> FreeTotals()
    {
        var all = Holdings.Totals();
        foreach (var item in Rolls.SetAside.Keys)
            if (all.TryGetValue(item, out var n))
                all[item] = Rolls.Free(item, n);
        return all;
    }

    /// <summary>You, with your bags less what your orchestrion rolls take.</summary>
    private PlayerSnapshot LeveSnapshot() => WithoutRolls(State.Snapshot(Data));

    private PlayerSnapshot WithoutRolls(PlayerSnapshot snap) =>
        Rolls.SetAside.Count == 0 ? snap : snap.WithItems(Rolls.FreeHere(snap.ItemCount, i => Holdings.Get(i).Total));

    private void WatchItems()
    {
        if (Materials is { } idx)
            Holdings.Watch(idx.Users.Keys.Concat(idx.DoneUsers.Keys).Concat(IngredientItems).Concat(rollItems));
    }

    /// <summary>Held leve materials no unfinished leve needs and no submersible part uses (empty until holdings are counted).</summary>
    public List<RetiredItem> RetiredForAllagan()
    {
        if (Materials is not { } idx || Holdings.Pass == 0)
            return new();
        var held = Holdings.Totals();
        return AllaganFilter.Retired(idx, i => held.GetValueOrDefault(i), KeepItems, Recipes.Name).Where(r => !RollsNeed(r.ItemId)).ToList();
    }

    /// <summary>Writes the retired list into Allagan Tools (Today and Materials tabs, /leve allagan).</summary>
    public void UpdateAllaganList()
    {
        if (Config.AllaganListSync)
            Allagan.Start(RetiredForAllagan());
        else
            mainWindow.OpenSettings();  // it's off by default; the setting says what it does
    }

    /// <summary>The material order's steps (empty until built, or with the level order chosen).</summary>
    public List<RetireStep> MaterialSteps { get; private set; } = new();

    /// <summary>The material order as a flat list of leves, or null while it's off or not built yet.</summary>
    public List<LeveInfo>? TradeOrder => Config.TradecraftOrder != 0 && MaterialSteps.Count > 0 ? materialOrder : null;

    private List<LeveInfo> materialOrder = new();

    /// <summary>Leves you can take that use an item on the "use first" list, as far as what you hold of it goes, in the
    /// order to do them (empty with no list).</summary>
    public List<LeveInfo> ListedLeves { get; private set; } = new();

    private bool UseFirstActive => Config.UseFirstOn && Config.UseFirstItems.Count > 0;

    /// <summary>Saves a change to the "use first" list and makes the order again.</summary>
    public void UseFirstChanged()
    {
        Config.Save();
        orderBuiltFor = -1;
        lastRead = DateTime.MinValue;
    }

    /// <summary>Every item some tradecraft leve uses, with its name (empty until the index is built).</summary>
    public Dictionary<uint, string> LeveItemNames()
    {
        if (Materials is not { } idx)
            return new();
        return idx.Users.Keys.Concat(idx.DoneUsers.Keys).Distinct().ToDictionary(i => i, Recipes.Name);
    }

    /// <summary>The listed items you hold that a leve uses, by name, or "" when the list didn't move it up.</summary>
    public string ListedItemsFor(uint leve) => ListedLeves.Any(l => l.Id == leve) && Materials?.ByLeve.GetValueOrDefault(leve) is { } uses
        ? string.Join(", ", Config.UseFirstItems.Where(i => uses.ContainsKey(i) && Holdings.Get(i).Total > 0).Select(Recipes.Name)) : "";
    private bool materialsDirty = true;
    private string materialsKey = "";
    private int orderBuiltFor = -1;
    private System.Threading.Tasks.Task? orderTask;
    private MaterialTooltip? materialTooltip;

    /// <summary>Why the material tooltip isn't set up yet, or "".</summary>
    public string MaterialTooltipIssue => materialTooltip?.LastIssue ?? "";

    private readonly WindowSystem windows = new("LeveMammet");
    private readonly MainWindow mainWindow;
    private readonly Widget widget;
    private readonly IDtrBarEntry dtrEntry;
    private DateTime lastRead = DateTime.MinValue;
    private bool readFailed;
    private ulong holdingsFor;

    public Plugin()
    {
        Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Data = LoadLeves();
        Prices = new MarketMammet(PluginInterface.GetPluginConfigDirectory());
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var sheets = new DalamudSheets(DataManager);
                var v = new VendorIndex(sheets);
                var prices = v.Prices();
                Log.Information($"Leve Mammet: {prices.Count} items sold by an NPC for gil, {v.ShopWithoutNpc.Count} in gil shops no NPC opens");
                Vendors = v;
                vendorPrices = prices;
            }
            catch (Exception e)
            {
                Log.Warning(e, "Leve Mammet: could not read NPC vendors");
            }
        });

        State.DoneChanged += MarkMaterialsDirty;
        materialTooltip = new MaterialTooltip(this);

        mainWindow = new MainWindow(this);
        widget = new Widget(this, mainWindow);
        windows.AddWindow(mainWindow);
        windows.AddWindow(widget);

        CommandManager.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Leve Mammet. '/leve widget' shows or hides the widget. '/leve teamcraft' opens a Teamcraft list import for today's leves in the Teamcraft desktop app. '/leve artisan' copies an Artisan crafting list for them. '/leve allagan' updates the Allagan Tools list (off by default, see Settings).",
        });

        dtrEntry = DtrBar.Get("Leve Mammet");
        dtrEntry.OnClick = _ => mainWindow.Toggle();

        PluginInterface.UiBuilder.Draw += windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi += mainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi += mainWindow.OpenSettings;
        Framework.Update += OnUpdate;
    }

    public void Dispose()
    {
        Framework.Update -= OnUpdate;
        Allagan.Abort();
        State.DoneChanged -= MarkMaterialsDirty;
        Prices.Dispose();
        materialTooltip?.Dispose();
        PluginInterface.UiBuilder.Draw -= windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= mainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi -= mainWindow.OpenSettings;
        CommandManager.RemoveHandler(Command);
        dtrEntry.Remove();
        windows.RemoveAllWindows();
    }

    private void OnUpdate(IFramework framework)
    {
        Allagan.Tick();  // first: an update in progress must finish even if you log out
        if (!ClientState.IsLoggedIn)
        {
            if (cleared)
                return;
            cleared = true;
            dtrEntry.Shown = false;
            State.Reset();
            Batch = null;
            BatchSteps = new();
            ResetRolls();
            return;
        }
        cleared = false;

        timer.Restart();
        if (PlayerState.ContentId is var me && me != 0 && me != holdingsFor)
        {
            holdingsFor = me;
            Holdings.Reset();
            ResetRolls();
            MaterialSteps = new();
            materialOrder = new();
            ListedLeves = new();
            orderBuiltFor = -1;
        }
        Holdings.Paused = Allagan.Busy;
        Holdings.Tick();
        timer.Mark("holdings");
        var now = DateTime.UtcNow;
        if ((now - lastRead).TotalSeconds < 1)
        {
            ReportSlow(now);
            return;
        }
        lastRead = now;

        try
        {
            State.Read(Data, now);
            timer.Mark("read");
            UpdateRolls(now);
            timer.Mark("rolls");
            Rescore(now);
            timer.Mark("rescore");
            if (State.Valid)
            {
                var snap = LeveSnapshot();
                if (State.Version != phasesFor)
                {
                    Phases = LeveMammet.Phases.Compute(Data, snap);
                    phasesFor = State.Version;
                }
                Current = LeveMammet.Phases.Current(Phases, Config.PinnedPhase);
                timer.Mark("phases");
                UpdateMaterials(snap);
                timer.Mark("materials");
                Batch = Batcher.Build(Data, Plan, snap, Current, State.Allowances, State.Journal,
                    Config.BatchSize, SkippedNow(now), TradeOrder, Repeats(snap), ListedLeves);
                timer.Mark("batch");
            }
            readFailed = false;
        }
        catch (Exception e)
        {
            // Log once per failure streak, not every second.
            if (!readFailed)
                Log.Error(e, "Failed to read leve state");
            readFailed = true;
        }

        UpdateBatchSteps();
        timer.Mark("batchSteps");
        Prices.Tick(Config, Plan, PricedItems, IngredientItems, HotItems, GameBusy, now, refreshNow);
        timer.Mark("prices");
        refreshNow = false;
        UpdateDtr(now);
        ReportSlow(now);
    }

    private void ResetRolls()
    {
        music.Reset();
        Rolls = EveryRoll = RollStock.None;
        rollsVersion++;
        rollsPending = true;
    }

    /// <summary>Logged out, and the last character's state is already cleared.</summary>
    private bool cleared;

    /// <summary>The <see cref="GameState.Version"/> the phases were computed for.</summary>
    private int phasesFor = -1;

    private readonly SectionTimer timer = new();
    private DateTime lastSlowReport = DateTime.MinValue;

    /// <summary>
    /// Logs which part of a slow update took the time (Dalamud's [HITCH] warning only names OnUpdate), at most once a
    /// minute. A garbage collection during the update shows as "gc" in the line.
    /// </summary>
    private void ReportSlow(DateTime now)
    {
        if (timer.TotalMs < 40 || now - lastSlowReport < TimeSpan.FromMinutes(1))
            return;
        lastSlowReport = now;
        Log.Warning($"Leve Mammet: slow update {timer.TotalMs:0} ms ({timer}); market refresh running: {Prices.Running}");
    }

    /// <summary>Items whose price matters today: today's leves and buy list, and the gil list's leves.</summary>
    private IReadOnlySet<uint> HotItems()
    {
        var hot = new HashSet<uint>();
        foreach (var r in Batch?.Rows ?? Enumerable.Empty<BatchRow>())
            if (r.Plan?.ItemId is { } i)
                hot.Add(i);
        foreach (var s in BatchSteps)
            if (s.How is "market" or "vendor")
                hot.Add(s.Item);
        if (Plan.Doc is { } doc)
            foreach (var id in doc.Spam)
                if (Plan[id]?.ItemId is { } i)
                    hot.Add(i);
        return hot;
    }

    private static readonly Dalamud.Game.ClientState.Conditions.ConditionFlag[] BusyFlags =
    [
        Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat,
        Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty,
        Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty56,
        Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty95,
        Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas,
        Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51,
    ];

    /// <summary>Combat, duties and zone changes: no background refresh starts then. Returns the flag, or "".</summary>
    private static string GameBusy() => BusyFlags.Where(f => Condition[f]).Select(f => f.ToString()).FirstOrDefault() ?? "";

    private void UpdateDtr(DateTime now)
    {
        dtrEntry.Shown = Config.ShowServerInfoBar && State.Valid;
        if (!dtrEntry.Shown)
            return;

        var phase = Current is { } c ? $" · P{c.Number}" + (c.FocusTotal > 0 ? $" {c.FocusDone}/{c.FocusTotal}" : "") : "";
        var text = $"Leves {State.Allowances}{phase}";
        var tooltip = $"{State.Allowances}/{GameState.AllowanceCap} allowances, +3 in {Fmt.Until(now, State.NextTickUtc)}"
            + (Current is { } p ? $"\nPhase {p.Number}: {p.Title}" + (p.Focus.Length > 0 ? $"\n{p.Focus} {p.FocusDone}/{p.FocusTotal}" : "") : "");
        // Only when it reads differently: setting either has Dalamud update the entry.
        if (text != dtrText)
            dtrEntry.Text = dtrText = text;
        if (tooltip != dtrTooltip)
            dtrEntry.Tooltip = dtrTooltip = tooltip;
    }

    private string dtrText = "";
    private string dtrTooltip = "";

    /// <summary>Leves skipped by hand whose skip hasn't run out.</summary>
    private void MarkMaterialsDirty() => materialsDirty = true;

    /// <summary>Tradecraft turn-in items: what the market mammet prices.</summary>
    private IReadOnlyCollection<uint> PricedItems =>
        pricedItems ??= Data.Leves.Where(l => l.Kind == LeveKind.Trade && l.TurnInItem != 0).Select(l => l.TurnInItem).ToHashSet();

    private HashSet<uint>? pricedItems;

    /// <summary>Everything below the turn-ins in their recipes (crystals included): priced on the data center and
    /// counted in your bags, so crafting can be priced.</summary>
    private IReadOnlyCollection<uint> IngredientItems => ingredientItems ??= CraftCoster.TreeItems(Recipes, PricedItems);

    private HashSet<uint>? ingredientItems;

    /// <summary>Prices crafting for the latest scoring (your class levels and what you hold then); null before that.</summary>
    public CraftCoster? Coster { get; private set; }

    /// <summary>How today's crafted turn-ins are made: held, bought and crafted parts, sharing one pool of what you hold.</summary>
    public List<CraftStep> BatchSteps { get; private set; } = new();

    private string batchStepsKey = "";
    private System.Threading.Tasks.Task<(PlanDoc Doc, CraftCoster? Coster)>? scoreTask;

    private void UpdateBatchSteps()
    {
        var coster = Coster;
        if (coster == null || Batch == null)
        {
            BatchSteps = new();
            batchStepsKey = "";
            return;
        }
        var groups = Batch.Rows.Where(r => r.Plan is { Crafted: true, ItemId: not null })
            .GroupBy(r => r.Plan!.ItemId!.Value)
            .Select(g => (Item: g.Key, Leve: g.First().Leve, Short: Batcher.Short(g)))
            .Where(g => g.Short > 0).ToList();
        var key = string.Join(",", groups.Select(g => $"{g.Item}:{g.Short}")) + "|" + Plan.Doc?.Meta.BuiltAt;
        if (key == batchStepsKey)
            return;
        batchStepsKey = key;
        var steps = new List<CraftStep>();
        var taken = new Dictionary<uint, int>();
        foreach (var g in groups)  // the coster prices from its own snapshot: no lock
            if (coster.TopRecipe(g.Item, g.Leve.ClassJobId) is { } recipe)
                coster.Craft(recipe, g.Short, taken, steps);
        BatchSteps = steps;
    }

    /// <summary>
    /// Re-prices every leve (Scorer) when new prices arrive, vendor prices are first read, the leves you can take
    /// change (the gil list skips locked ones) or the market settings change.
    /// </summary>
    private void Rescore(DateTime now)
    {
        if (vendorPrices == null)
            return;
        if (scoreTask is { IsCompleted: true } done)
        {
            scoreTask = null;
            if (done.IsCompletedSuccessfully)
            {
                Plan.Set(done.Result.Doc);
                Coster = done.Result.Coster;
                batchStepsKey = "";
                // No MarkMaterialsDirty here: UpdateMaterials' key changes when the plan's turn-ins do.
            }
            else
                Log.Error(done.Exception!, "Leve Mammet: scoring failed");
        }
        if (scoreTask != null)
            return;
        // Checked every second, so the key is only numbers; the lists scoring takes are built once it has to run.
        long hubs = 0;
        var crafterLevels = 0;
        if (State.Valid)
        {
            foreach (var h in State.HubsDone)
                hubs += h;  // the open hubs decide which leves are locked
            var hash = new HashCode();
            foreach (var c in LeveData.Crafters)
                hash.Add(State.ClassLevels.GetValueOrDefault(c));
            crafterLevels = hash.ToHashCode();
        }
        var key = new ScoreKey(Config.DataCenter, Config.HomeWorld, State.Valid, State.Valid ? State.HubsDone.Count : 0, hubs,
            crafterLevels, Holdings.Version, Holdings.Pass > 0, Config.RepeatTurnIns, rollsVersion);
        if (!Prices.Changed && key == scoredFor && Plan.Doc != null)
            return;
        Prices.Changed = false;
        scoredFor = key;
        var locked = State.Valid ? Data.Leves.Where(l => !State.IsUnlocked(l)).Select(l => l.Id).ToHashSet() : null;
        // Crafting is priced with your crafter levels and what you hold (refreshed about once a minute).
        var levels = State.Valid ? LeveData.Crafters.ToDictionary(c => c, c => State.ClassLevels.GetValueOrDefault(c)) : null;
        var held = Holdings.Pass > 0 ? FreeTotals() : new Dictionary<uint, int>();
        var recipes = Recipes;
        var vendors = vendorPrices;
        var (dc, home) = (Config.DataCenter, Config.HomeWorld);
        var (repeat, cap) = (Config.RepeatTurnIns, State.LevelCap);
        // Scored on a copy, so neither this thread nor the price fetch waits on the other while scoring runs, and the
        // coster it returns keeps pricing from that same copy.
        MarketStore store;
        lock (Prices.Store)
            store = Prices.Store.Snapshot();
        scoreTask = System.Threading.Tasks.Task.Run(() =>
        {
            var coster = levels == null ? null
                : new CraftCoster(recipes, store, vendors, c => levels.GetValueOrDefault(c), held);
            return (Scorer.Score(Data, store, vendors, locked, dc, home, DateTimeOffset.UtcNow, coster,
                l => RepeatRule.Fixed(repeat, l, levels?.GetValueOrDefault(l.ClassJobId) ?? 0, cap)), coster);
        });
    }

    /// <summary>Re-fetch every price now (Settings button).</summary>
    public void RefreshPricesNow() => refreshNow = true;

    /// <summary>
    /// Leve tables from the game, with each leve's giver from the giver table shipped with the plugin (the game only
    /// says who you hand a leve in to).
    /// </summary>
    private LeveData LoadLeves()
    {
        var data = new LeveData(new DalamudSheets(DataManager), LeveGiver.Embedded());
        Log.Information($"Leve Mammet: {data.Leves.Count} leves loaded, {data.GiversApplied} placed at their giver");
        foreach (var p in data.GiverProblems.Take(20))
            Log.Warning("Leve giver: " + p);
        return data;
    }

    /// <summary>Rebuilds the where-used index when leves finish or settings change, and the material order (in the
    /// background) after each pass over what you hold.</summary>
    private void UpdateMaterials(PlayerSnapshot snap)
    {
        // Keyed on the plan's turn-in counts, not its build time: every re-score has a new build time, and this index
        // is rebuilt on the game's thread.
        var key = $"{Config.CountLargeLeves}|{Config.RepeatTurnIns}|{TurnInsKey()}|{string.Join(",", LeveData.Crafters.Select(c => snap.ClassLevel(c)))}";
        if (materialsDirty || Materials == null || key != materialsKey)
        {
            var repeats = Repeats(snap);
            Materials = MaterialIndex.Build(Recipes,
                Data.Leves.Where(l => l.Kind == LeveKind.Trade && (Config.CountLargeLeves || !l.Large)),
                l => !snap.IsDone(l.Id), repeats.Wanted, snap.ClassLevel);
            WatchItems();
            materialsDirty = false;
            materialsKey = key;
            orderBuiltFor = -1;
        }

        if (!UseFirstActive && ListedLeves.Count > 0)
            ListedLeves = new();
        if ((Config.TradecraftOrder == 0 && !UseFirstActive) || orderTask is { IsCompleted: false } || Holdings.Pass == 0)
            return;
        var stamp = Holdings.Version * 4 + Config.TradecraftOrder;
        if (stamp == orderBuiltFor)
            return;
        orderBuiltFor = stamp;
        var idx = Materials;
        var held = FreeTotals();
        var leves = Data.Leves.Where(l => l.Kind == LeveKind.Trade && !l.Large && !snap.IsDone(l.Id)).ToList();
        var npa = leves.ToDictionary(l => l.Id, l => Plan[l.Id]?.NetPerAllowance);
        var rule = Config.TradecraftOrder == 2 ? RetireRule.HeldFewestLeves : RetireRule.HeldLowestLevel;
        var first = UseFirstActive ? Config.UseFirstItems.ToHashSet() : null;
        var canTake = leves.Where(snap.CanTake).Select(l => l.Id).ToHashSet();
        var firstOnly = Config.TradecraftOrder == 0; // the level order takes over after the listed items
        orderTask = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var steps = MaterialOrder.Build(idx, leves, i => held.GetValueOrDefault(i), l => npa.GetValueOrDefault(l.Id), rule, first, firstOnly,
                    l => canTake.Contains(l.Id));
                materialOrder = MaterialOrder.Flatten(steps);
                MaterialSteps = steps;
                ListedLeves = MaterialOrder.Flatten(steps.Where(s => s.Listed));
            }
            catch (Exception e)
            {
                Log.Error(e, "Leve Mammet: could not build the material order");
            }
        });
    }

    private DateTimeOffset? turnInsKeyFor;
    private string turnInsKey = "";

    /// <summary>The plan's extra turn-ins per tradecraft leve (all the index uses from the plan), worked out once per plan.</summary>
    private string TurnInsKey()
    {
        var built = Plan.Doc?.Meta.BuiltAt;
        if (built != turnInsKeyFor)
        {
            turnInsKeyFor = built;
            var h = new HashCode();
            foreach (var l in Data.Leves)
                if (l.Kind == LeveKind.Trade)
                    h.Add(Plan[l.Id]?.ExtraTurnIns ?? 0);
            turnInsKey = (Plan.Doc == null ? "none" : "") + h.ToHashCode();
        }
        return turnInsKey;
    }

    /// <summary>The tooltip line for an item in a tradecraft leve's recipe tree, or "" for other items.</summary>
    public string MaterialLine(uint item)
    {
        if (Materials is not { } idx || !idx.Knows(item))
            return "";
        var h = Holdings.Get(item);
        var where = Holdings.Source == "Allagan Tools"
            ? $"bags {h.Bags}, saddlebag {h.Saddlebag}, retainers {h.Retainers}"
            : $"bags {h.Bags}, saddlebag {h.Saddlebag}; retainers not counted without Allagan Tools";
        var rolls = "";
        if (EveryRoll.Needed.TryGetValue(item, out var forRolls))
            rolls = $"\nYour unlearned orchestrion rolls take {forRolls}" +
                    (Rolls.SetAside.TryGetValue(item, out var kept) ? $"; {kept} of yours set aside for the copies you hold." : ".");
        if (idx.Users.TryGetValue(item, out var users))
        {
            var shown = string.Join(", ", users.Take(3).Select(u => $"{LeveData.Abbr(u.Leve.ClassJobId)} Lv {u.Leve.Level}"));
            return $"{MaterialTooltip.Marker} still needed by {users.Count} leve{(users.Count == 1 ? "" : "s")} you haven't done " +
                   $"({shown}{(users.Count > 3 ? " …" : "")}), {users.Sum(u => u.Amount)} in all if crafted from scratch.\n" +
                   $"You hold {h.Total} ({where}).{rolls}";
        }
        return $"{MaterialTooltip.Marker} no leve you haven't done uses this any more " +
               $"({idx.DoneUsers.GetValueOrDefault(item)} finished leve{(idx.DoneUsers.GetValueOrDefault(item) == 1 ? "" : "s")} did" +
               $"{(Config.CountLargeLeves ? "" : "; (L) leves not counted")}).\n" +
               $"You hold {h.Total} ({where}). Other recipes may still use it.{rolls}";
    }

    private static readonly HashSet<uint> NoneSkipped = new();

    private HashSet<uint> SkippedNow(DateTime now)
    {
        if (Config.Skipped.Count == 0)
            return NoneSkipped;
        var expired = Config.Skipped.Where(s => s.Value <= now).Select(s => s.Key).ToList();
        if (expired.Count > 0)
        {
            foreach (var id in expired)
                Config.Skipped.Remove(id);
            Config.Save();
        }
        return Config.Skipped.Keys.ToHashSet();
    }

    /// <summary>Skips a leve until the next allowance tick, or un-skips it.</summary>
    public void ToggleSkip(uint leveId)
    {
        if (!Config.Skipped.Remove(leveId))
            Config.Skipped[leveId] = State.NextTickUtc;
        Config.Save();
        lastRead = DateTime.MinValue; // rebuild the batch on the next frame
    }

    /// <summary>Opens the map with a flag on the NPC who gives a "Leves of …" quest.</summary>
    public void FlagHub(LeveHub hub) =>
        GameGui.OpenMapWithMapLink(new MapLinkPayload(hub.Territory, hub.Map, hub.X, hub.Y));

    /// <summary>
    /// One line on story progress: the newest expansion whose leves are open, and what opens the next hub.
    /// </summary>
    public (string Open, string Next, LeveHub? NextHub) StoryProgress()
    {
        var hubs = Data.Hubs.Where(h => h.Expansion > 0).OrderBy(h => h.Expansion).ToList();
        var done = hubs.LastOrDefault(h => State.HubsDone.Contains(h.QuestId));
        var next = hubs.FirstOrDefault(h => !State.HubsDone.Contains(h.QuestId));
        var open = done == null ? "A Realm Reborn leves" : $"leves through {done.ExpansionName} ({done.Place})";
        if (next == null)
            return ($"Every leve hub is open, {open}.", "", null);
        var how = State.HubsAvailable.Contains(next.QuestId)
            ? $"available now: take \"{next.Name}\" from {next.Issuer} in {next.Place} ({next.X:0.0}, {next.Y:0.0})"
            : "needs main story " + string.Join(" and ", next.Requires.Select(r => $"\"{r.Name}\""));
        return ($"Open: {open}.", $"{next.ExpansionName} leves ({next.Place}, {Data.Leves.Count(l => l.UnlockQuest == next.QuestId)}): {how}.", next);
    }

    /// <summary>Opens the map with a flag on a leve's levemete.</summary>
    public void FlagLevemete(LeveInfo leve)
    {
        if (!leve.HasLocation)
            return;
        GameGui.OpenMapWithMapLink(new MapLinkPayload(leve.Territory, leve.Map, leve.X, leve.Y));
    }

    public void FlagVendor(VendorSpot v) =>
        GameGui.OpenMapWithMapLink(new MapLinkPayload(v.Territory, v.Map, v.X, v.Y));

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("widget", StringComparison.OrdinalIgnoreCase))
        {
            Config.ShowWidget = !Config.ShowWidget;
            widget.DismissedUntilUtc = null;
            Config.Save();
            return;
        }
        if (args.Trim().Equals("allagan", StringComparison.OrdinalIgnoreCase))
        {
            UpdateAllaganList();
            return;
        }
        if (args.Trim().Equals("artisan", StringComparison.OrdinalIgnoreCase))
        {
            mainWindow.RequestArtisan(scope: 0);
            return;
        }
        if (args.Trim().Equals("teamcraft", StringComparison.OrdinalIgnoreCase))
        {
            mainWindow.RequestTeamcraft(scope: 0, open: true);
            return;
        }
        mainWindow.Toggle();
    }

    private Dictionary<uint, PlanRow> TodayRows() =>
        Batch?.Rows.Where(r => r.Plan != null).ToDictionary(r => r.Leve.Id, r => r.Plan!) ?? new();

    /// <summary>Tradecraft leves (with how many times each) for a crafting list scope: 0 today, 1 one crafter, 2 all.</summary>
    public List<(LeveInfo Leve, int Times)> CraftLeves(int scope, uint classJob)
    {
        if (scope == 0)
            return Batch?.Rows.Select(r => (r.Leve, r.Times)).ToList() ?? new();
        var snap = LeveSnapshot();
        var candidates = Data.Leves
            .Where(l => l.Kind == LeveKind.Trade && !l.Large && (scope == 2 || l.ClassJobId == classJob)
                        && snap.CanTake(l) && (State.Journal.Contains(l.Id) || !Config.Skipped.ContainsKey(l.Id))
                        // Filter "craft it" here too, so the cap counts only leves that make the list.
                        && (!Config.CraftOnlyCraftIt || Plan[l.Id]?.CraftIt == true));
        return CraftPlanner.PickLeves(candidates, State.Journal, CraftLeveCap, Plan, TradeOrder, ReadyNow(snap), ListedLeves);
    }

    private List<TurnIn> ReadyNow(PlayerSnapshot snap) =>
        TurnIns.Ready(Data, snap, State.Journal, Config.Skipped.Keys.ToHashSet(), Repeats(snap));

    /// <summary>How many turn-ins each leve should get, from the repeat setting and your levels.</summary>
    private RepeatRule Repeats(PlayerSnapshot snap) => new(Config.RepeatTurnIns, Plan, snap.ClassLevel, snap.LevelCap);

    /// <summary>Changes the repeat setting; the lists follow on the next frame, the gil once the leves are scored again.</summary>
    public void SetRepeatMode(RepeatMode mode)
    {
        Config.RepeatTurnIns = mode;
        Config.Save();
        lastRead = DateTime.MinValue;
    }

    /// <summary>
    /// What you already hold for a crafting list's leves, so it only makes the missing turn-ins: today's ready rows, or
    /// every ready leve for the other lists.
    /// </summary>
    private Dictionary<uint, TurnIn> CoveredLeves(int scope, PlayerSnapshot snap) => (scope == 0
            ? Batch?.Rows.Select(r => r.Ready).OfType<TurnIn>() ?? []
            : ReadyNow(snap))
        .ToDictionary(t => t.Leve.Id);

    /// <summary>
    /// What to hand in right now, every crafter, for all the allowances you have; and the turn-in items you
    /// hold that it leaves out. The journal's 16 slots don't limit it: they free up again as you hand leves in.
    /// </summary>
    /// Items in your retainers and saddlebag count too (through Allagan Tools): the fetch list says what to take out
    /// first. <c>Away</c> is false when they couldn't be read.
    /// </summary>
    public (Batch Plan, List<LeftOut> LeftOut, List<FetchLine> Fetch, bool Away) BuildBagPlan()
    {
        var bags = State.Snapshot(Data);
        RememberRetainers();
        var away = Holdings.Away(TurnInItems.Contains, Config.RetainerNames);
        var snap = away == null ? bags : bags.WithItems((i, hq) => bags.ItemCount(i, hq) + away.Count(i, hq));
        snap = WithoutRolls(snap);
        var ready = ReadyNow(snap);
        var (planned, fetch) = TurnIns.Fetches(TurnIns.Fit(ready, State.Allowances), bags.ItemCount, away ?? AwayStock.None);
        // The saddlebag is counted once Allagan Tools answers, so only the Armoury Chest is left to mention.
        Func<uint, string> elsewhere = away == null ? State.Elsewhere : i => State.Elsewhere(i) == "Armoury Chest" ? "Armoury Chest" : "";
        var leftOut = TurnIns.NotPlanned(Data, snap, ready, planned, Config.Skipped.Keys.ToHashSet(), elsewhere);
        foreach (var (item, n) in Rolls.SetAside.Where(kv => TurnInItems.Contains(kv.Key)))
        {
            leftOut.RemoveAll(x => x.ItemId == item);
            leftOut.Add(new LeftOut(item, Recipes.Name(item), $"{n} set aside for orchestrion rolls"));
        }
        return (Batcher.FromBag(Plan, ready, planned), leftOut, fetch, away != null);
    }

    private HashSet<uint>? turnInItems;
    private HashSet<uint> TurnInItems => turnInItems ??= Data.Leves.Where(l => l.Kind == LeveKind.Trade && l.TurnInItem != 0).Select(l => l.TurnInItem).ToHashSet();

    /// <summary>Keeps your retainers' names (the game lists them once you've used a summoning bell this session).</summary>
    private unsafe void RememberRetainers()
    {
        var rm = FFXIVClientStructs.FFXIV.Client.Game.RetainerManager.Instance();
        if (rm == null)
            return;
        var changed = false;
        foreach (ref var r in rm->Retainers)
            if (r.RetainerId != 0 && r.NameString.Length > 0 && Config.RetainerNames.GetValueOrDefault(r.RetainerId) != r.NameString)
            {
                Config.RetainerNames[r.RetainerId] = r.NameString;
                changed = true;
            }
        if (changed)
            Config.Save();
    }

    /// <summary>New leves a crafter list plans for: the typed number, your allowances now, or −1 for no cap.</summary>
    public int CraftLeveCap => !Config.CraftLimitToAllowances ? -1
        : Config.CraftLeveCount > 0 ? Config.CraftLeveCount : State.Allowances;

    public CraftPlan BuildCraftPlan(int scope, uint classJob)
    {
        var snap = LeveSnapshot();
        var needs = CraftPlanner.NeedsFor(CraftLeves(scope, classJob), Plan, Config.CraftHqWithoutPlan, Config.CraftOnlyCraftIt,
            Config.CraftSubtractCarried ? CoveredLeves(scope, snap) : null, Repeats(snap), scope == 0 ? TodayRows() : null);
        Func<uint, bool, int> have = Config.CraftSubtractCarried ? snap.ItemCount : (_, _) => 0;
        return CraftPlanner.Build(Recipes, needs, snap.ClassLevel, have);
    }

    /// <summary>The same leves as an Artisan list: crafts per recipe, with intermediates if that's on.</summary>
    /// <param name="intermediates">Also craft the ingredients that have recipes; null = the Crafting tab's setting.</param>
    public ArtisanPlan BuildArtisanPlan(int scope, uint classJob, bool? intermediates = null)
    {
        var snap = LeveSnapshot();
        var needs = CraftPlanner.NeedsFor(CraftLeves(scope, classJob), Plan, Config.CraftHqWithoutPlan, Config.CraftOnlyCraftIt,
            Config.CraftSubtractCarried ? CoveredLeves(scope, snap) : null, Repeats(snap), scope == 0 ? TodayRows() : null);
        Func<uint, bool, int> have = Config.CraftSubtractCarried ? snap.ItemCount : (_, _) => 0;
        var withIntermediates = intermediates ?? Config.ArtisanIntermediates;
        return ArtisanPlan.Build(Recipes, needs, snap.ClassLevel, have, withIntermediates,
            withIntermediates && Coster is { } coster ? CraftedIngredients(coster, needs).Contains : null);
    }

    /// <summary>
    /// The intermediates the plan crafts for these turn-ins (held materials first, then the cheaper of buying or
    /// crafting each); the rest are cheaper to buy, so the Artisan list leaves them out.
    /// </summary>
    public HashSet<uint> CraftedIngredients(CraftCoster coster, IEnumerable<CraftNeed> needs)
    {
        var taken = new Dictionary<uint, int>();
        var steps = new List<CraftStep>();
        foreach (var n in needs.Where(n => n.Count > 0))  // the coster prices from its own snapshot: no lock
            if (coster.TopRecipe(n.ItemId, n.ClassJobId) is { } r)
                coster.Craft(r, n.Count, taken, steps);
        return steps.Where(s => s.How == "craft" && s.Depth > 0).Select(s => s.Item).ToHashSet();
    }
}

public static class Fmt
{
    /// <summary>"4:12" under a day, "2d 3h" beyond.</summary>
    public static string Until(DateTime nowUtc, DateTime thenUtc)
    {
        var t = thenUtc - nowUtc;
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 24 ? $"{(int)t.TotalDays}d {t.Hours}h" : $"{(int)t.TotalHours}:{t.Minutes:00}";
    }

    public static string N(int n) => n.ToString("N0");

    /// <summary>"3 hours ago", "6 days ago" for a Unix time.</summary>
    public static string Ago(long unixSeconds)
    {
        var t = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
        if (t.TotalMinutes < 90) return $"{Math.Max(1, (int)t.TotalMinutes)} min ago";
        if (t.TotalHours < 48) return $"{(int)t.TotalHours} hours ago";
        return $"{(int)t.TotalDays} days ago";
    }
}

/// <summary>
/// Times the parts of one update; counts garbage collections that happened during it. One is kept and restarted every
/// frame, so timing allocates nothing.
/// </summary>
internal sealed class SectionTimer
{
    private readonly System.Diagnostics.Stopwatch watch = new();
    private int gen2, gen0;
    private readonly List<(string Name, double Ms)> parts = new();
    private double last;

    public void Restart()
    {
        parts.Clear();
        last = 0;
        gen2 = GC.CollectionCount(2);
        gen0 = GC.CollectionCount(0);
        watch.Restart();
    }

    public double TotalMs => watch.Elapsed.TotalMilliseconds;

    public void Mark(string name)
    {
        var t = watch.Elapsed.TotalMilliseconds;
        parts.Add((name, t - last));
        last = t;
    }

    public override string ToString() =>
        string.Join(", ", parts.Where(p => p.Ms >= 1).Select(p => $"{p.Name} {p.Ms:0}"))
        + $"; gc gen0 +{GC.CollectionCount(0) - gen0}, gen2 +{GC.CollectionCount(2) - gen2}";
}
