using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using RancourousIvory.Theme;

namespace LeveMammet;

public sealed class MainWindow : ThemedWindow
{
    private readonly Plugin plugin;
    private readonly BatchView todayView;
    private readonly BatchView bagView;
    private bool selectSettings;

    public MainWindow(Plugin plugin) : base("Leve Mammet###LeveMammetMain")
    {
        this.plugin = plugin;
        todayView = new BatchView(plugin, detailed: true);
        bagView = new BatchView(plugin, detailed: true, bagOnly: true);
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(520, 360), MaximumSize = new Vector2(2000, 2000) };
        Size = new Vector2(720, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void OpenSettings()
    {
        IsOpen = true;
        selectSettings = true;
    }

    public override void Draw()
    {
        if (!plugin.State.Valid)
        {
            ImGui.TextUnformatted("Log in to a character to see your leves.");
            DrawSettings();
            return;
        }

        if (pendingTeamcraft is { } tc)
        {
            pendingTeamcraft = null;
            Teamcraft(tc.Scope, tc.Open);
        }
        if (pendingArtisan is { } artisanScope)
        {
            pendingArtisan = null;
            CopyArtisan(artisanScope);
        }

        if (!ImGui.BeginTabBar("tabs"))
            return;
        if (ImGui.BeginTabItem("Today"))
        {
            DrawToday();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Plan"))
        {
            DrawPlan();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Crafting", selectCrafting ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
        {
            selectCrafting = false;
            DrawCrafting();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Materials"))
        {
            DrawMaterials();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Checks"))
        {
            DrawChecks();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Settings", selectSettings ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
        {
            selectSettings = false;
            DrawSettings();
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    // -------------------------------------------------------------- crafting

    private bool selectCrafting;
    private CraftPlan? craftPlan;
    private CraftKey craftKey;
    private string craftSummary = "";
    private string craftAbove = "";
    private List<CraftRow> craftRows = new();

    /// <summary>A line of the crafting tables as text, made when the list is rebuilt rather than every frame.</summary>
    private sealed record CraftRow(Vector4 Colour, string Item, string Crafter, string Make, string Have, string For, string Tooltip);
    private DateTime craftBuilt;
    private string craftStatus = "";
    private string craftLeves = "";

    private static readonly string[] ScopeLabels = ["Today's leves", "One crafter", "Every crafter"];

    /// <summary>Settings that change the list; the preview is rebuilt when they change, or every 5 s.</summary>
    private readonly record struct CraftKey(int Scope, uint Class, bool SubtractCarried, bool OnlyCraftIt, bool HqWithoutPlan,
        int LeveCap, int Journal, DateTimeOffset? PlanBuilt, bool Intermediates, RepeatMode Repeat);

    private CraftKey KeyFor(int scope, bool intermediates)
    {
        var c = plugin.Config;
        return new(scope, c.CraftClass, c.CraftSubtractCarried, c.CraftOnlyCraftIt, c.CraftHqWithoutPlan, plugin.CraftLeveCap,
            plugin.State.Journal.Count, plugin.Plan.Doc?.Meta.BuiltAt, intermediates, c.RepeatTurnIns);
    }

    private string Crafter(RecipeInfo r) => $"{plugin.Data.ClassName(r.ClassJobId)} {r.Level}";

    private CraftPlan CurrentCraftPlan(int scope, bool force = false)
    {
        var key = KeyFor(scope, false);
        if (force || craftPlan == null || key != craftKey || (DateTime.UtcNow - craftBuilt).TotalSeconds > 5)
        {
            craftPlan = plugin.BuildCraftPlan(scope, plugin.Config.CraftClass);
            var leves = plugin.CraftLeves(scope, plugin.Config.CraftClass);
            var inJournal = leves.Count(l => plugin.State.Journal.Contains(l.Leve.Id));
            craftLeves = leves.Count == 0 ? "no leves"
                : $"{leves.Count} leves" + (inJournal > 0 ? $" ({inJournal} in journal)" : "")
                + (leves.Count > 0 ? $", Lv {leves.Min(l => l.Leve.Level)}–{leves.Max(l => l.Leve.Level)}" : "");
            craftSummary = $"{craftLeves}: {craftPlan.ToMake.Count()} items, {craftPlan.Items} to make";
            var above = craftPlan.ToMake.Where(l => l.AboveLevel).ToList();
            craftAbove = above.Count == 0 ? "" :
                $"{above.Count} recipes are above your crafter level: {string.Join(", ", above.Take(5).Select(l => $"{l.Item} ({Crafter(l.Recipe)})"))}";
            craftRows = craftPlan.Lines.Select(l =>
            {
                var who = string.Join(", ", l.Leves);
                return new CraftRow(l.ToMake == 0 ? Widget.Grey : l.AboveLevel ? Widget.Amber : Vector4.One, (l.Hq ? "HQ " : "") + l.Item,
                    Crafter(l.Recipe), l.ToMake == 0 ? "—" : l.ToMake.ToString(), $"{Math.Min(l.Have, l.Needed)}/{l.Needed}",
                    who.Length > 60 ? who[..57] + "…" : who, string.Join("\n", l.Leves));
            }).ToList();
            craftKey = key;
            craftBuilt = DateTime.UtcNow;
        }
        return craftPlan;
    }

    private (int Scope, bool Open)? pendingTeamcraft;

    /// <summary>Shows the Crafting tab and makes the Teamcraft link on its next draw (the clipboard needs an ImGui frame).</summary>
    public void RequestTeamcraft(int scope, bool open)
    {
        pendingTeamcraft = (scope, open);
        IsOpen = true;
        selectCrafting = true;
        showBagPlan = false;
    }

    private int? pendingArtisan;
    private ArtisanPlan? artisanPlan;
    private CraftKey artisanKey;
    private string artisanSummary = "";
    private List<CraftRow> artisanRows = new();
    private List<(Vector4 Colour, string Text)> artisanRaw = new();
    private DateTime artisanBuilt;

    public void RequestArtisan(int scope)
    {
        pendingArtisan = scope;
        IsOpen = true;
        selectCrafting = true;
        showBagPlan = false;
    }

    private ArtisanPlan CurrentArtisanPlan(int scope, bool force = false)
    {
        var key = KeyFor(scope, plugin.Config.ArtisanIntermediates);
        if (force || artisanPlan == null || key != artisanKey || (DateTime.UtcNow - artisanBuilt).TotalSeconds > 5)
        {
            artisanPlan = plugin.BuildArtisanPlan(scope, plugin.Config.CraftClass);
            artisanSummary = $"{artisanPlan.ToCraft.Count()} recipes, {artisanPlan.Crafts} crafts";
            artisanRows = artisanPlan.Lines.Select(l => new CraftRow(l.Crafts == 0 ? Widget.Grey : l.AboveLevel ? Widget.Amber : Vector4.One,
                (l.Final ? "" : "  ") + (l.Hq ? "HQ " : "") + l.Item, Crafter(l.Recipe),
                l.Crafts == 0 ? "—" : l.Recipe.Yield > 1 ? $"{l.Crafts} (×{l.Recipe.Yield})" : l.Crafts.ToString(),
                $"{Math.Min(l.Have, l.Needed)}/{l.Needed}", "", l.Final ? string.Join("\n", l.Leves) : "Ingredient")).ToList();
            artisanRaw = artisanPlan.Raw.Select(m => (m.Have >= m.Needed ? Widget.Grey : Vector4.One, $"  {m.Item}: {m.Have}/{m.Needed}")).ToList();
            artisanKey = key;
            artisanBuilt = DateTime.UtcNow;
        }
        return artisanPlan;
    }

    private string ArtisanListName(int scope) => scope switch
    {
        0 => $"Leve Mammet: today {DateTime.Now:MMM d}",
        1 => $"Leve Mammet: {plugin.Data.ClassName(plugin.Config.CraftClass)} leves {DateTime.Now:MMM d}",
        _ => $"Leve Mammet: all tradecraft leves {DateTime.Now:MMM d}",
    };

    /// <summary>Copies the Artisan list (its own export format) to the clipboard.</summary>
    private void CopyArtisan(int scope)
    {
        if (!plugin.State.Valid)
            return;
        plugin.Config.CraftScope = scope;
        var ap = CurrentArtisanPlan(scope, force: true);
        if (ap.IsEmpty)
        {
            craftStatus = "Nothing to craft: you carry everything these leves need, or there are no tradecraft leves in scope.";
            return;
        }
        ImGui.SetClipboardText(ap.ToJson(ArtisanListName(scope), skipIfEnough: !plugin.Config.CraftSubtractCarried));
        craftStatus = $"Copied the Artisan list: {ap.ToCraft.Count()} recipes, {ap.Crafts} crafts, at {DateTime.Now:HH:mm}. " +
                      "In Artisan: Crafting Lists → Import List From Clipboard (Artisan Export).";
    }

    /// <summary>
    /// Opens the import in the Teamcraft desktop app (starting it if needed), or only copies the
    /// teamcraft:// link. Nothing goes to the browser.
    /// </summary>
    private void Teamcraft(int scope, bool open)
    {
        if (!plugin.State.Valid)
            return;
        plugin.Config.CraftScope = scope;
        var cp = CurrentCraftPlan(scope, force: true);
        if (cp.IsEmpty)
        {
            craftStatus = "Nothing to make: you carry everything these leves need, or there are no tradecraft leves in scope.";
            return;
        }
        var link = cp.ToTeamcraftLink();
        var what = $"the Teamcraft import for {cp.ToMake.Count()} items ({cp.Items} to make) at {DateTime.Now:HH:mm}";
        if (!open)
        {
            ImGui.SetClipboardText(link);
            craftStatus = $"Copied {what}. Paste it into Run (Win+R) to open it in the Teamcraft app.";
            return;
        }
        if (!CraftPlan.TeamcraftAppInstalled())
        {
            craftStatus = "The Teamcraft desktop app isn't installed (no teamcraft:// links on this PC). Get it from ffxivteamcraft.com.";
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link) { UseShellExecute = true });
            craftStatus = $"Sent {what} to the Teamcraft app. In Teamcraft, pick a list (or a new one) and confirm the import.";
        }
        catch (Exception e)
        {
            Plugin.Log.Warning(e, "Opening the Teamcraft app failed");
            craftStatus = "Couldn't open the Teamcraft app: " + e.Message;
        }
    }

    private static readonly (RepeatMode Mode, string Label, string Tip)[] RepeatChoices =
    [
        (RepeatMode.MaxXp, "Max XP", "Every turn-in a leve allows (3, or 6 on some (L) leves), HQ first.\n" +
                                     "A crafter at the level cap gets no XP, so there only the extra turn-ins that pay are planned."),
        (RepeatMode.AchievementOnly, "Achievement only", "One turn-in per leve, which is all the achievement needs. NQ goes first, and\n" +
                                                         "the rest of what you hold stays free for other leves."),
    ];

    /// <summary>The repeat turn-ins choice, shown on Today and Crafting (one setting).</summary>
    private void DrawRepeatChoice()
    {
        ImGui.TextUnformatted("Repeat turn-ins:");
        foreach (var (mode, label, tip) in RepeatChoices)
        {
            ImGui.SameLine();
            if (ImGui.RadioButton(label, plugin.Config.RepeatTurnIns == mode) && plugin.Config.RepeatTurnIns != mode)
                plugin.SetRepeatMode(mode);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(tip);
        }
    }

    private bool showBagPlan;
    private string bagPartial = "";
    private string bagAway = "";
    private List<string> bagFetch = new();
    private Batch? bagPlan;
    private string bagSummary = "";
    private List<string> bagLeftOut = new();
    private DateTime bagPlanFor;

    /// <summary>
    /// "Plan turn-ins from bag": the leves you can hand in with what's in your bags. Remade after each read of the game
    /// (about once a second), so a leve drops off as soon as it's handed in.
    /// </summary>
    private void DrawBagPlan()
    {
        if (bagPlan == null || bagPlanFor != plugin.State.ReadUtc)
        {
            bagPlanFor = plugin.State.ReadUtc;
            (bagPlan, var leftOut, var fetch, var away) = plugin.BuildBagPlan();
            bagFetch = fetch.Select(f => $"{f.Where}: {f.Qty}× {(f.Hq ? "HQ " : "")}{f.Name}").ToList();
            bagAway = away ? "" : "Retainers and saddlebag not counted: Allagan Tools isn't answering.";
            bagSummary = $"{bagPlan.Rows.Count()} leves ready, {bagPlan.NewAllowances} of your {plugin.State.Allowances} allowances" +
                         (bagPlan.MoreReady > 0 ? $"; {bagPlan.MoreReady} more ready when you have the allowances" : "");
            var partial = bagPlan.Rows.Where(r => r.Ready is { Missing: > 0 }).ToList();
            bagPartial = partial.Count == 0 ? "" : $"{(partial.Count == 1 ? "1 leve has" : $"{partial.Count} leves have")} only some of the turn-ins " +
                         $"({partial.Sum(r => r.Ready!.More)} items short). Handing in now gives up the rest; the crafting list makes what's missing.";
            bagLeftOut = leftOut.Select(x => $"{x.Item}: {x.Why}").ToList();
        }
        ImGui.TextColored(Widget.Grey, "Counts your bags, retainers and saddlebag. Grouped by levemete, most XP per allowance first. Right-click a leve to skip it until the next allowances.");
        if (bagAway.Length > 0)
            ImGui.TextColored(Widget.Amber, bagAway);
        ImGui.TextColored(Widget.Green, bagSummary);
        if (bagPlan.NewAllowances > 0 && bagPlan.Rows.Count() > Batcher.JournalMax)
            ImGui.TextColored(Widget.Grey, $"The journal holds {Batcher.JournalMax} leves at a time: hand some in, then accept more.");
        if (bagPartial.Length > 0)
            ImGui.TextColored(Widget.Amber, bagPartial);
        ImGui.BeginChild("bagplan", Vector2.Zero, true);
        if (bagFetch.Count > 0)
        {
            ImGui.TextColored(Widget.Amber, "Fetch first (the levemete only takes items from your bags):");
            ImGui.Indent();
            foreach (var line in bagFetch)
                ImGui.TextUnformatted(line);
            ImGui.Unindent();
            ImGui.Spacing();
        }
        if (bagPlan.IsEmpty)
            ImGui.TextColored(Widget.Grey, "Nothing you hold can be handed in for a leve you can take now.");
        else
            bagView.Draw(bagPlan);
        if (bagLeftOut.Count > 0 && ImGui.CollapsingHeader($"Turn-in items you hold that aren't in the plan ({bagLeftOut.Count})###leftout"))
            foreach (var line in bagLeftOut)
                ImGui.TextWrapped(line);
        ImGui.EndChild();
    }

    private void DrawCrafting()
    {
        var c = plugin.Config;
        var changed = false;
        if (ImGui.Button(showBagPlan ? "Back to the crafting list" : "Plan turn-ins from bag"))
            showBagPlan = !showBagPlan;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Lists the tradecraft leves you can hand in with what you hold, every crafter: bags, retainers and saddlebag\n(retainers through Allagan Tools). Items outside your bags are listed to fetch first.");
        ImGui.SameLine();
        DrawRepeatChoice();
        if (showBagPlan)
        {
            DrawBagPlan();
            return;
        }
        ImGui.TextWrapped("Makes a Teamcraft import link or an Artisan crafting list for the turn-in items of tradecraft leves. " +
                          "Teamcraft works out the intermediates itself; for Artisan, Leve Mammet adds them. " +
                          "HQ follows the leve plan (HQ when that pays). Only leves you can take now are included.");

        var scope = c.CraftScope;
        for (var i = 0; i < ScopeLabels.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            if (ImGui.RadioButton(ScopeLabels[i], ref scope, i))
            {
                c.CraftScope = scope;
                changed = true;
            }
        }
        if (scope == 1)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(160);
            if (ImGui.BeginCombo("##class", plugin.Data.ClassName(c.CraftClass)))
            {
                foreach (var cj in LeveData.Crafters)
                    if (ImGui.Selectable($"{plugin.Data.ClassName(cj)} (Lv {plugin.State.ClassLevels.GetValueOrDefault(cj)})", cj == c.CraftClass))
                    {
                        c.CraftClass = cj;
                        changed = true;
                    }
                ImGui.EndCombo();
            }
        }
        if (scope != 0)
        {
            changed |= ImGui.Checkbox("Only as many leves as I can take:", ref c.CraftLimitToAllowances);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Plans the leves you'd take next, in today's tradecraft order (levemete by levemete, lowest level first),\n" +
                                 "up to this many allowances. Leves already in your journal are always included and don't count.\n" +
                                 "Off: every leve for the crafter(s) you can take now.");
            if (c.CraftLimitToAllowances)
            {
                ImGui.SameLine();
                ImGui.SetNextItemWidth(90);
                var count = c.CraftLeveCount > 0 ? c.CraftLeveCount : plugin.State.Allowances;
                if (ImGui.InputInt("##leveCount", ref count, 1, 10))
                {
                    count = Math.Clamp(count, 0, GameState.AllowanceCap);
                    // Typing your current allowances back in returns to following them as they change.
                    c.CraftLeveCount = count == plugin.State.Allowances ? 0 : count;
                    changed = true;
                }
                ImGui.SameLine();
                ImGui.TextColored(Widget.Grey, c.CraftLeveCount > 0
                    ? $"new leves (you have {plugin.State.Allowances} allowances)"
                    : "new leves = your allowances now");
                if (c.CraftLeveCount > 0)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Use my allowances"))
                    {
                        c.CraftLeveCount = 0;
                        changed = true;
                    }
                }
            }
        }

        changed |= ImGui.Checkbox("Subtract what I carry", ref c.CraftSubtractCarried);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Lists only what's missing (HQ turn-ins count only HQ items).\nOff: the full amounts, and Artisan's \"skip items you already have enough of\" is turned on.");
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Only \"craft it\" leves", ref c.CraftOnlyCraftIt);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Only leves whose item costs far more to buy than the leve pays (from the leve plan).");
        ImGui.SameLine();
        changed |= ImGui.Checkbox("HQ when the plan has no data", ref c.CraftHqWithoutPlan);
        if (changed)
            c.Save();

        var cp = CurrentCraftPlan(scope);
        if (ImGui.Button("Open in Teamcraft app"))
            Teamcraft(scope, open: true);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Opens the import in the Teamcraft desktop app (starts it if it isn't running).");
        ImGui.SameLine();
        if (ImGui.Button("Copy Teamcraft link"))
            Teamcraft(scope, open: false);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Copies the teamcraft:// link for the desktop app.");
        ImGui.SameLine();
        ImGui.TextColored(Widget.Grey, craftSummary);

        CurrentArtisanPlan(scope);
        if (ImGui.Button("Copy Artisan list"))
            CopyArtisan(scope);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Then in Artisan: Crafting Lists → Import List From Clipboard (Artisan Export).");
        ImGui.SameLine();
        if (ImGui.Checkbox("Artisan: craft intermediates too", ref c.ArtisanIntermediates))
            c.Save();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Also craft the intermediates the plan crafts (ingots, lumber, flour …), deepest first,\nbecause Artisan crafts exactly the recipes listed. Ones cheaper to buy (or held) are left out.\nOff: only the turn-in items.");
        ImGui.SameLine();
        ImGui.TextColored(Widget.Grey, artisanSummary);

        if (craftStatus.Length > 0)
            ImGui.TextColored(Widget.Green, craftStatus);
        ImGui.TextColored(Widget.Grey, "'/leve teamcraft' opens today's leves in the Teamcraft app; '/leve artisan' copies the Artisan list.");
        if (cp.NoRecipe.Count > 0)
            ImGui.TextColored(Widget.Amber, "No recipe: " + string.Join(", ", cp.NoRecipe));
        if (craftAbove.Length > 0)
            ImGui.TextColored(Widget.Amber, craftAbove);

        ImGui.BeginChild("craftlines", Vector2.Zero, true);
        if (ImGui.BeginTable("crafts", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Item");
            ImGui.TableSetupColumn("Crafter", ImGuiTableColumnFlags.WidthFixed, 120);
            ImGui.TableSetupColumn("To make", ImGuiTableColumnFlags.WidthFixed, 60);
            ImGui.TableSetupColumn("Have / need", ImGuiTableColumnFlags.WidthFixed, 90);
            ImGui.TableSetupColumn("For", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableHeadersRow();
            foreach (var row in craftRows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextColored(row.Colour, row.Item);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Crafter);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Make);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Have);
                ImGui.TableNextColumn();
                ImGui.TextColored(Widget.Grey, row.For);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(row.Tooltip);
            }
            ImGui.EndTable();
        }

        if (ImGui.CollapsingHeader($"Artisan list ({artisanSummary})"))
            DrawArtisanLines();
        ImGui.EndChild();
    }

    /// <summary>The Artisan list in craft order (intermediates indented), and the raw materials it uses.</summary>
    private void DrawArtisanLines()
    {
        if (ImGui.BeginTable("artisan", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Recipe");
            ImGui.TableSetupColumn("Crafter", ImGuiTableColumnFlags.WidthFixed, 120);
            ImGui.TableSetupColumn("Crafts", ImGuiTableColumnFlags.WidthFixed, 70);
            ImGui.TableSetupColumn("Have / need", ImGuiTableColumnFlags.WidthFixed, 90);
            ImGui.TableHeadersRow();
            foreach (var row in artisanRows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextColored(row.Colour, row.Item);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(row.Tooltip);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Crafter);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Make);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Have);
            }
            ImGui.EndTable();
        }
        if (artisanRaw.Count > 0)
        {
            ImGui.TextUnformatted($"Raw materials and crystals ({artisanRaw.Count})");
            foreach (var (colour, text) in artisanRaw)
                ImGui.TextColored(colour, text);
        }
    }

    // ----------------------------------------------------------------- today

    private void DrawToday()
    {
        var s = plugin.State;
        var current = plugin.Current;
        if (current == null)
            return;

        ImGui.TextUnformatted($"Phase {current.Number}" + (current.Focus.Length > 0 ? $" · {current.Focus}" : "") + $" · {s.Allowances} allowances, +3 in {Fmt.Until(DateTime.UtcNow, s.NextTickUtc)}");
        ImGui.TextColored(Widget.Grey,
            $"Up to {plugin.Config.BatchSize} allowances per session: your journal first, then leves you can hand in from your bags. " +
            "Amber dots are in your journal. Right-click a leve to skip it until the next allowances.");
        if (plugin.Plan.Doc == null)
            ImGui.TextColored(Widget.Amber, "Working out gil and turn-in items...");
        if (plugin.ListedLeves.Count > 0)
            ImGui.TextColored(Widget.Grey, "Next come leves that use an item on your \"use first\" list (Materials tab).");
        if (current.Number == 3 && plugin.TradeOrder != null)
            ImGui.TextColored(Widget.Grey, "Other tradecraft follows the material order, every crafter (Materials tab).");
        else if (current.Number == 3 && plugin.Config.TradecraftOrder != 0)
            ImGui.TextColored(Widget.Grey, "The material order is still being built (counting what you hold); level order until then.");
        DrawRepeatChoice();
        ImGui.Separator();

        if (plugin.Batch is { } batch)
        {
            todayView.Draw(batch);
            if (batch.MoreReady > 0)
            {
                ImGui.TextColored(Widget.Green, $"{batch.MoreReady} more leves are ready to hand in from your bags.");
                ImGui.SameLine();
                if (ImGui.SmallButton("Show them all"))
                    showBagPlan = selectCrafting = true;
            }
            DrawTodayArtisan(batch);
            DrawAllaganButton();
        }

        if (plugin.Config.Skipped.Count > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(Widget.Grey, $"Skipped until the next allowances: {string.Join(", ", plugin.Config.Skipped.Keys.Select(id => plugin.Data.ById.TryGetValue(id, out var l) ? l.Name : id.ToString()))}");
            ImGui.SameLine();
            if (ImGui.SmallButton("Clear"))
            {
                plugin.Config.Skipped.Clear();
                plugin.Config.Save();
            }
        }
    }

    private List<RetiredItem> retiredPreview = new();
    private (int Submarine, int Food) kept;
    private DateTime retiredBuilt;

    /// <summary>
    /// "Update Allagan Tools list": writes held leve materials no unfinished leve needs (and no submersible part
    /// uses) into Allagan Tools as a curated list. Hover for the items.
    /// </summary>
    private void DrawAllaganButton()
    {
        if (!plugin.Config.AllaganListSync)
            return;
        if ((DateTime.UtcNow - retiredBuilt).TotalSeconds > 10)
        {
            retiredPreview = plugin.RetiredForAllagan();
            kept = plugin.KeptCounts();
            retiredBuilt = DateTime.UtcNow;
        }
        var sync = plugin.Allagan;
        ImGui.BeginDisabled(sync.Busy || plugin.Holdings.Pass == 0 || retiredPreview.Count == 0);
        if (ImGui.Button($"Update Allagan Tools list ({retiredPreview.Count})"))
            plugin.UpdateAllaganList();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            var top = string.Join("\n", retiredPreview.Take(25).Select(r => $"{r.Held}× {r.Name} ({r.DoneLeves} finished leves used it)"));
            ImGui.SetTooltip($"Writes \"{AllaganFilter.ListName}\" into Allagan Tools as a curated list:\n" +
                             "materials you hold that no unfinished leve needs (crystals, draughts and other medicine left out).\n" +
                             $"Kept off because submersibles use them (parts, repair materials, ceruleum tanks): {kept.Submarine}.\n" +
                             $"Kept off because Dawntrail's top foods use them: {kept.Food}.\n" +
                             (plugin.EveryRoll.Needed.Count > 0 ? "Materials for orchestrion rolls you haven't learned are left out too.\n" : "") +
                             "Allagan Tools is unloaded for a moment while its config is written, then loaded again.\n\n" +
                             (plugin.Holdings.Pass == 0 ? "Still counting what you hold..." :
                              retiredPreview.Count == 0 ? "Nothing to list: every leve material you hold is still needed." :
                              top + (retiredPreview.Count > 25 ? $"\n... and {retiredPreview.Count - 25} more" : "")) +
                             (plugin.Holdings.Source == "Allagan Tools" ? "" : "\n\nCounting bags and saddlebag only (Allagan Tools isn't answering)."));
        }
        if (sync.Status.Length > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(sync.Failed ? Widget.Amber : Widget.Grey, sync.Status);
        }
    }

    private string todayArtisanStatus = "";

    /// <summary>Buttons under today's leves: copy an Artisan list of the turn-in items, or of them and their prerequisites, or make an Allagan Tools craft list.</summary>
    private void DrawTodayArtisan(Batch batch)
    {
        if (!batch.Rows.Any(r => r.Leve.Kind == LeveKind.Trade))
            return;
        ImGui.Spacing();
        if (ImGui.Button("Artisan list: turn-in items"))
            CopyTodayArtisan(intermediates: false);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Copies an Artisan crafting list of the items today's tradecraft leves turn in.\n" +
                             "In Artisan: Crafting Lists → Import List From Clipboard (Artisan Export).");
        ImGui.SameLine();
        if (ImGui.Button("Artisan list + prerequisites"))
            CopyTodayArtisan(intermediates: true);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Also crafts the intermediates the plan crafts (all the way down), deepest first,\n" +
                             "so Artisan makes them before the turn-in items. Ones cheaper to buy are left\n" +
                             "out: they're on the buy list.");
        ImGui.SameLine();
        if (ImGui.Button("Allagan Tools craft list"))
            SendTodayAllagan();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Makes a craft list in Allagan Tools of the items today's tradecraft leves turn in.\n" +
                             "Allagan Tools works out the ingredients itself. It can't be told which items should\n" +
                             "be HQ: set that on the list. Its other lists aren't touched.");
        if (todayArtisanStatus.Length > 0)
            ImGui.TextColored(todayWarn ? Widget.Amber : Widget.Grey, todayArtisanStatus);
    }

    private bool todayWarn;

    private void SendTodayAllagan()
    {
        if (!plugin.State.Valid)
            return;
        var result = plugin.SendTodayToAllagan();
        todayArtisanStatus = result.Message;
        todayWarn = !result.Ok;
    }

    private void CopyTodayArtisan(bool intermediates)
    {
        if (!plugin.State.Valid)
            return;
        todayWarn = false;
        var ap = plugin.BuildArtisanPlan(0, plugin.Config.CraftClass, intermediates);
        if (ap.IsEmpty)
        {
            todayArtisanStatus = "Nothing to craft: you carry everything today's tradecraft leves need" +
                                 (plugin.Config.CraftOnlyCraftIt ? " (only \"craft it\" leves count, Crafting tab)." : ".");
            return;
        }
        var name = $"Leve Mammet: today {DateTime.Now:MMM d}" + (intermediates ? " + prerequisites" : "");
        ImGui.SetClipboardText(ap.ToJson(name, skipIfEnough: !plugin.Config.CraftSubtractCarried));
        todayArtisanStatus = $"Copied \"{name}\": {ap.ToCraft.Count()} recipes, {ap.Crafts} crafts, at {DateTime.Now:HH:mm}. " +
                             "In Artisan: Crafting Lists → Import List From Clipboard (Artisan Export).";
    }

    // ------------------------------------------------------------------ materials

    private static readonly string[] OrderLabels =
        ["Level order (levemete by levemete)", "Retire held materials, lowest level first", "Retire held materials, fewest leves first"];

    private string gilLine = "";
    private DateTime gilBuilt;
    private int retiredHeldCount;
    private string retiredHeldText = "";

    /// <summary>"Next to retire" as text, remade after each read of the game (about once a second), not every frame.</summary>
    private sealed record RetireRow(string Material, string Held, List<(bool CanTake, string Text)> Leves);

    private List<RetireRow> retireRows = new();
    private DateTime retireRowsFor;

    private List<RetireRow> RetireRows()
    {
        if (retireRowsFor == plugin.State.ReadUtc)
            return retireRows;
        retireRowsFor = plugin.State.ReadUtc;
        var snap = plugin.State.Snapshot(plugin.Data);
        return retireRows = plugin.MaterialSteps.Take(25).Select(s => new RetireRow(plugin.Recipes.Name(s.Material),
            Fmt.N(plugin.Holdings.Get(s.Material).Total),
            s.Leves.Select((l, i) => (snap.CanTake(l), $"{(i > 0 ? ", " : "")}{LeveData.Abbr(l.ClassJobId)} {l.Level} {l.Name}")).ToList())).ToList();
    }

    private void DrawMaterials()
    {
        var c = plugin.Config;
        var changed = false;
        ImGui.TextWrapped("Orders tradecraft leves to get crafting materials out of your bags, retainers and saddlebag: " +
                          "each step picks a material you hold and does every unfinished leve that uses it, so it isn't needed any more. " +
                          "Used for today's leves (phase 3) and the capped crafting lists.");
        var order = c.TradecraftOrder;
        for (var i = 0; i < OrderLabels.Length; i++)
            if (ImGui.RadioButton(OrderLabels[i], ref order, i))
            {
                c.TradecraftOrder = order;
                changed = true;
            }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Retires the most held materials per leve, but the leves are higher level (and pay more).");
        changed |= ImGui.Checkbox("Count unfinished (L) leves as still to do", ref c.CountLargeLeves);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("On: a material only an (L) leve still uses counts as still needed.\nOff: (L) leves are ignored, so more materials count as no longer used.");
        changed |= ImGui.Checkbox("Add a \"Leve material\" line to item tooltips", ref c.MaterialTooltip);
        if (ImGui.Checkbox("Keep what your orchestrion rolls need (Music Mammet)", ref c.CountRollNeeds))
        {
            changed = true;
            plugin.RollNeedsChanged();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("On: inks, blank rolls and the materials to craft them are set aside for the rolls your faded copies can make.\n" +
                             "Leves don't count or use them, so the plan crafts or buys its own. Needs the Music Mammet plugin.");
        if (changed)
            c.Save();
        if (c.CountRollNeeds)
        {
            var aside = plugin.Rolls.SetAside;
            ImGui.TextColored(Widget.Grey, !plugin.MusicKnown ? "Music Mammet isn't installed, or is still counting your copies: nothing is set aside."
                : aside.Count == 0 ? "Nothing you hold is needed for the rolls your copies can make."
                : $"Set aside for orchestrion rolls: {aside.Values.Sum()} of {aside.Count} item{(aside.Count == 1 ? "" : "s")} (hover for the list).");
            if (aside.Count > 0 && ImGui.IsItemHovered())
                ImGui.SetTooltip(string.Join("\n", aside.Select(kv => $"{kv.Value}× {plugin.Recipes.Name(kv.Key)}").Order()));
        }
        ImGui.Spacing();
        DrawAllaganButton();
        ImGui.Separator();

        if (plugin.Materials is not { } idx)
        {
            ImGui.TextColored(Widget.Grey, "Log in to build the material index.");
            return;
        }
        ImGui.TextColored(Widget.Grey,
            $"{idx.ByLeve.Count} unfinished tradecraft leves use {idx.Users.Count} items (crystals not counted). " +
            $"Holdings: {(plugin.Holdings.Source.Length > 0 ? plugin.Holdings.Source : "counting…")}." +
            (plugin.MaterialTooltipIssue.Length > 0 && c.MaterialTooltip ? $" Tooltip: {plugin.MaterialTooltipIssue}" : ""));

        if ((DateTime.UtcNow - gilBuilt).TotalSeconds > 5)
            RebuildMaterialSummary(idx);
        if (gilLine.Length > 0)
            ImGui.TextWrapped(gilLine);

        ImGui.Spacing();
        if (ImGui.CollapsingHeader($"Use these items first ({c.UseFirstItems.Count})###usefirst", ImGuiTreeNodeFlags.DefaultOpen))
            DrawUseFirst();
        if (ImGui.CollapsingHeader($"Held, but no leve you haven't done uses them ({retiredHeldCount})"))
        {
            ImGui.TextColored(Widget.Grey, "Other recipes, custom deliveries or Grand Company turn-ins may still want these: check before selling.");
            ImGui.TextWrapped(retiredHeldText);
        }
        if (ImGui.CollapsingHeader("Next to retire", ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (plugin.MaterialSteps.Count == 0 || c.TradecraftOrder == 0)
            {
                ImGui.TextColored(Widget.Grey, c.TradecraftOrder == 0 ? "The level order is chosen." : "Building the order once your holdings are counted…");
                return;
            }
            if (ImGui.BeginTable("retire", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Material", ImGuiTableColumnFlags.WidthFixed, 200);
                ImGui.TableSetupColumn("You hold", ImGuiTableColumnFlags.WidthFixed, 70);
                ImGui.TableSetupColumn("Leves (grey: you can't take it yet)");
                ImGui.TableHeadersRow();
                foreach (var row in RetireRows())
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.Material);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.Held);
                    ImGui.TableNextColumn();
                    for (var i = 0; i < row.Leves.Count; i++)
                    {
                        if (i > 0) ImGui.SameLine(0, 0);
                        ImGui.TextColored(row.Leves[i].CanTake ? Widget.Green : Widget.Grey, row.Leves[i].Text);
                    }
                }
                ImGui.EndTable();
            }
        }
    }

    private string useFirstInput = "";
    private string useFirstMatchedFor = "";
    private List<(uint Item, string Name)> useFirstMatches = new();
    private string useFirstStatus = "";
    private bool useFirstWarn;

    /// <summary>One line of the "use first" table, remade after each read of the game (about once a second) or a change.</summary>
    private sealed record UseFirstRow(uint Item, string Name, string Held, string Needed, string Leves);

    private List<UseFirstRow> useFirstRows = new();
    private DateTime useFirstRowsFor;

    private List<UseFirstRow> UseFirstRows()
    {
        if (useFirstRowsFor == plugin.State.ReadUtc || plugin.Materials is not { } idx)
            return useFirstRows;
        useFirstRowsFor = plugin.State.ReadUtc;
        var snap = plugin.State.Snapshot(plugin.Data);
        return useFirstRows = plugin.Config.UseFirstItems.Select(i =>
        {
            var users = (idx.Users.GetValueOrDefault(i) ?? new()).Where(u => !u.Leve.Large).ToList();
            var held = plugin.Holdings.Get(i).Total;
            var ahead = plugin.ListedLeves.Count(l => idx.ByLeve.GetValueOrDefault(l.Id)?.ContainsKey(i) == true);
            var why = held == 0 ? "none in stock, so it moves nothing up"
                : plugin.Rolls.SetAside.GetValueOrDefault(i) >= held ? "all of it is set aside for orchestrion rolls" : ahead > 0 ? $"{ahead} go first"
                : !users.Any(u => snap.CanTake(u.Leve)) ? "none you can take yet" : "none go first (too few in stock, or not counted yet)";
            // A leve can go first for another listed item, so an item you hold none of never claims it.
            return new UseFirstRow(i, plugin.Recipes.Name(i), Fmt.N(held), users.Count == 0 ? "" : Fmt.N(users.Sum(u => u.Amount)),
                users.Count == 0 ? "none left" : $"{users.Count}: {why}");
        }).ToList();
    }

    private void UseFirstEdited()
    {
        useFirstRowsFor = DateTime.MinValue;
        plugin.UseFirstChanged();
    }

    /// <summary>The "use first" list: add by name or from the clipboard, and what's left to do for each item.</summary>
    private void DrawUseFirst()
    {
        var c = plugin.Config;
        ImGui.TextWrapped("Leves that need one of these items, anywhere in their recipe, go ahead of the other new leves in today's leves " +
                          "(whatever the phase) and the capped crafting lists, as far as what you hold goes (bags, saddlebag and retainers). " +
                          "An item you have none of moves nothing up. Leves in your journal or ready to hand in still come first.");
        if (ImGui.Checkbox("Do leves that use these items first", ref c.UseFirstOn))
            UseFirstEdited();

        if (ImGui.Button("Add from clipboard"))
        {
            var (items, unknown) = UseFirst.Parse(ImGui.GetClipboardText() ?? "", plugin.LeveItemNames());
            var fresh = items.Where(i => !c.UseFirstItems.Contains(i)).ToList();
            c.UseFirstItems.AddRange(fresh);
            useFirstWarn = unknown.Count > 0 || items.Count == 0;
            useFirstStatus = $"Added {fresh.Count} items." + (items.Count > fresh.Count ? $" {items.Count - fresh.Count} were already listed." : "") +
                             (unknown.Count > 0 ? $" No tradecraft leve uses: {string.Join(", ", unknown.Take(10).Select(u => u.Length > 40 ? u[..40] + "…" : u))}" +
                                                  (unknown.Count > 10 ? $" and {unknown.Count - 10} more." : ".") : "");
            if (fresh.Count > 0)
                UseFirstEdited();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Copy a list of item names first, one per line.");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(220);
        ImGui.InputTextWithHint("##usefirst", "or type an item name", ref useFirstInput, 80);
        if (c.UseFirstItems.Count > 0)
        {
            ImGui.SameLine();
            ImGui.BeginDisabled(!ImGui.GetIO().KeyCtrl);
            if (ImGui.Button("Clear list"))
            {
                c.UseFirstItems.Clear();
                useFirstStatus = "";
                UseFirstEdited();
            }
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Hold Ctrl to clear the list.");
        }

        if (useFirstInput != useFirstMatchedFor)
        {
            useFirstMatchedFor = useFirstInput;
            var q = useFirstInput.Trim();
            useFirstMatches = q.Length < 2 ? new() : plugin.LeveItemNames().Where(k => k.Value.Contains(q, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(k => k.Value.StartsWith(q, StringComparison.OrdinalIgnoreCase)).ThenBy(k => k.Value)
                .Take(8).Select(k => (k.Key, k.Value)).ToList();
        }
        foreach (var (item, name) in useFirstMatches)
            if (ImGui.Selectable($"  + {name}{(c.UseFirstItems.Contains(item) ? " (listed)" : "")}###add{item}") && !c.UseFirstItems.Contains(item))
            {
                c.UseFirstItems.Add(item);
                useFirstInput = useFirstStatus = "";
                UseFirstEdited();
            }
        if (useFirstInput.Trim().Length >= 2 && useFirstMatches.Count == 0)
            ImGui.TextColored(Widget.Grey, "No tradecraft leve uses an item with that name.");
        if (useFirstStatus.Length > 0)
        {
            ImGui.PushTextWrapPos();
            ImGui.TextColored(useFirstWarn ? Widget.Amber : Widget.Green, useFirstStatus);
            ImGui.PopTextWrapPos();
        }

        if (c.UseFirstItems.Count == 0 || !ImGui.BeginTable("usefirstitems", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            return;
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 24);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthFixed, 200);
        ImGui.TableSetupColumn("You hold", ImGuiTableColumnFlags.WidthFixed, 70);
        ImGui.TableSetupColumn("They need", ImGuiTableColumnFlags.WidthFixed, 80);
        ImGui.TableSetupColumn("Leves left");
        ImGui.TableHeadersRow();
        foreach (var row in UseFirstRows())
        {
            ImGui.PushID((int)row.Item);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (ImGui.SmallButton("×"))
            {
                c.UseFirstItems.Remove(row.Item);
                UseFirstEdited();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Take it off the list");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Name);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Held);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Needed);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("For every leve left, with everything crafted from scratch.");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Leves);
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>The gil comparison (first leves you can take now, material order vs level order) and the retired-but-held list.</summary>
    private void RebuildMaterialSummary(MaterialIndex idx)
    {
        gilBuilt = DateTime.UtcNow;
        var retired = idx.DoneUsers.Keys.Where(i => !idx.StillNeeded(i) && !plugin.RollsNeed(i))
            .Select(i => (Name: plugin.Recipes.Name(i), Held: plugin.Holdings.Get(i).Total))
            .Where(x => x.Held > 0).OrderBy(x => x.Name).ToList();
        retiredHeldCount = retired.Count;
        retiredHeldText = string.Join(", ", retired.Select(x => $"{x.Name} ×{x.Held}"));
        gilLine = "";
        if (plugin.TradeOrder is not { } mat || plugin.Plan.Doc == null)
            return;
        var snap = plugin.State.Snapshot(plugin.Data);
        var takeable = mat.Where(snap.CanTake).ToList();
        var level = CraftPlanner.LevelOrder(takeable, plugin.Plan).ToList();
        var n = Math.Max(10, plugin.State.Allowances);
        var (m, lv) = CraftPlanner.CompareGil(takeable, level, n, plugin.Plan);
        gilLine = $"Your next {Math.Min(n, takeable.Count)} leves pay {Fmt.N((int)m)} gil per allowance in this order, " +
                  $"{Fmt.N((int)lv)} in the level order ({(m >= lv ? "+" : "−")}{Fmt.N((int)Math.Abs(m - lv))}; gross, from the leve plan).";
    }

    // ------------------------------------------------------------------ plan

    /// <summary>The Plan tab's story line and leves, remade after each read of the game (about once a second).</summary>
    private sealed record PlanText(string Open, string Next, LeveHub? NextHub, List<PlanGroup> Groups);

    private sealed record PlanGroup(string Id, string Heading, LeveInfo First, List<(bool InJournal, string Text)> Leves, string More);

    private PlanText? planText;
    private DateTime planTextFor;

    private PlanText CurrentPlanText(PhaseStatus current)
    {
        if (planText != null && planTextFor == plugin.State.ReadUtc)
            return planText;
        planTextFor = plugin.State.ReadUtc;
        var (open, next, hub) = plugin.StoryProgress();
        var groups = new List<PlanGroup>();
        foreach (var g in Phases.Candidates(plugin.Data, plugin.State.Snapshot(plugin.Data), current))
        {
            var count = g.Count();
            groups.Add(new PlanGroup(g.Key, $"{g.Key} · {count}", g.First(), g.Take(12).Select(l =>
            {
                var inJournal = plugin.State.Journal.Contains(l.Id);
                return (inJournal, $"Lv {l.Level,3}  {l.Name}{(l.Large ? " (L)" : "")}{(inJournal ? "  · in journal" : "")}");
            }).ToList(), count > 12 ? $"… and {count - 12} more" : ""));
        }
        return planText = new PlanText(open, "Locked: " + next, hub, groups);
    }

    private void DrawPlan()
    {
        var phases = plugin.Phases;
        var current = plugin.Current;
        if (phases.Count == 0 || current == null)
            return;

        ImGui.TextWrapped("The phases of the leve plan, ordered by achievements per allowance, with progress from the leves the game says you've finished.");

        // Story progress: which leve hubs your character has opened.
        var text = CurrentPlanText(current);
        ImGui.TextColored(Widget.Green, text.Open);
        if (text.NextHub is { } nextHub)
        {
            ImGui.PushID("nexthub");
            if (Dalamud.Interface.Components.ImGuiComponents.IconButton(Dalamud.Interface.FontAwesomeIcon.Flag))
                plugin.FlagHub(nextHub);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Flag {nextHub.Issuer} on the map");
            ImGui.PopID();
            ImGui.SameLine();
            ImGui.TextColored(Widget.Amber, text.Next);
        }
        ImGui.TextColored(Widget.Grey, "Locked leves aren't suggested, but still count in the phase totals.");

        if (ImGui.BeginTable("phases", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, 20);
            ImGui.TableSetupColumn("Phase");
            ImGui.TableSetupColumn("Allowances", ImGuiTableColumnFlags.WidthFixed, 80);
            ImGui.TableSetupColumn("Days at 6", ImGuiTableColumnFlags.WidthFixed, 70);
            ImGui.TableSetupColumn("Now", ImGuiTableColumnFlags.WidthFixed, 50);
            ImGui.TableHeadersRow();
            foreach (var p in phases)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var colour = p.Finished ? Widget.Green : p == current ? Widget.Amber : Widget.Grey;
                ImGui.TextColored(colour, p.Finished ? "✓" : p.Number.ToString());
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(p.Title);
                ImGui.TextColored(Widget.Grey, p.Unlocks);
                if (p.Focus.Length > 0 && !p.Finished)
                    ImGui.TextUnformatted($"{p.Focus}: {p.FocusDone}/{p.FocusTotal}");
                if (p.Note.Length > 0 && !p.Finished)
                    ImGui.TextColored(Widget.Grey, p.Note);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(p.Remaining < 0 ? $"~{Fmt.N(Phases.PayrollAllowances)}" : Fmt.N(p.Remaining));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(p.Remaining < 0 ? $"~{Phases.PayrollAllowances / 6}" : Fmt.N((p.Remaining + 5) / 6));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(p.Remaining == 0 ? "" : p.DoableNow.ToString());
            }
            ImGui.EndTable();
        }

        ImGui.Spacing();
        ImGui.TextUnformatted($"Doable now for phase {current.Number}" + (current.Focus.Length > 0 ? $" · {current.Focus}" : ""));
        ImGui.TextColored(Widget.Grey, $"Grouped by levemete, {(Phases.LowestFirst(current) ? "lowest" : "highest")} level first. Click the flag to put the levemete on the map.");
        if (text.Groups.Count == 0)
        {
            ImGui.TextColored(Widget.Grey, current.Number == 6
                ? "Today's gil leves are on the Today tab."
                : "Nothing to take right now.");
            return;
        }

        ImGui.BeginChild("candidates", Vector2.Zero, true);
        foreach (var g in text.Groups)
        {
            ImGui.PushID(g.Id);
            if (g.First.HasLocation && Dalamud.Interface.Components.ImGuiComponents.IconButton(Dalamud.Interface.FontAwesomeIcon.Flag))
                plugin.FlagLevemete(g.First);
            ImGui.SameLine();
            ImGui.TextUnformatted(g.Heading);
            ImGui.Indent();
            foreach (var (inJournal, line) in g.Leves)
                ImGui.TextColored(inJournal ? Widget.Amber : Vector4.One, line);
            if (g.More.Length > 0)
                ImGui.TextColored(Widget.Grey, g.More);
            ImGui.Unindent();
            ImGui.PopID();
        }
        ImGui.EndChild();
    }

    // ---------------------------------------------------------------- checks

    /// <summary>The Checks tab's counts over every leve, remade after each read of the game (about once a second).</summary>
    private sealed record CheckText(string Levels, List<(string Kind, string Who, string Normal, string Large)> Done,
        List<(string Quest, string Expansion, string Leves, Vector4 Colour, string State)> Hubs);

    private CheckText? checkText;
    private DateTime checkTextFor;

    private CheckText CurrentCheckText()
    {
        if (checkText != null && checkTextFor == plugin.State.ReadUtc)
            return checkText;
        checkTextFor = plugin.State.ReadUtc;
        var s = plugin.State;
        var d = plugin.Data;
        var levels = "Class levels: " + string.Join(", ", LeveData.Crafters.Concat(LeveData.Gatherers).Select(c => $"{d.ClassName(c)[..3].ToUpperInvariant()} {s.ClassLevels.GetValueOrDefault(c)}"));
        var done = d.Leves.GroupBy(l => (l.Kind, Who: l.ClassJobId != 0 ? d.ClassName(l.ClassJobId) : l.GrandCompany != 0 ? LeveData.GcNames[l.GrandCompany] : "General"))
            .Select(g =>
            {
                var large = g.Count(l => l.Large);
                return (g.Key.Kind.ToString(), g.Key.Who, $"{g.Count(l => !l.Large && s.Done.Contains(l.Id))}/{g.Count(l => !l.Large)}",
                    large == 0 ? "" : $"{g.Count(l => l.Large && s.Done.Contains(l.Id))}/{large}");
            }).ToList();
        var hubs = d.Hubs.OrderBy(h => h.Expansion).ThenBy(h => h.QuestId).Select(h =>
        {
            var (colour, state) = s.HubsDone.Contains(h.QuestId) ? (Widget.Green, "done")
                : s.HubsAvailable.Contains(h.QuestId) ? (Widget.Amber, $"available from {h.Issuer}, {h.Place} ({h.X:0.0}, {h.Y:0.0})")
                : (Widget.Red, "needs " + string.Join(", ", h.Requires.Select(q => $"{q.Name}{(GameState.QuestDone(q.Id) ? " ✓" : "")}")));
            return (h.Name, h.ExpansionName, d.Leves.Count(l => l.UnlockQuest == h.QuestId).ToString(), colour, state);
        }).ToList();
        return checkText = new CheckText(levels, done, hubs);
    }

    /// <summary>The raw values the plugin reads, to confirm them in game.</summary>
    private void DrawChecks()
    {
        var s = plugin.State;
        var d = plugin.Data;
        var text = CurrentCheckText();
        ImGui.TextWrapped("What Leve Mammet reads from the game. Compare with the game's own windows to confirm the reads are right.");
        ImGui.Spacing();

        ImGui.TextUnformatted($"Allowances: {s.Allowances} (the Journal's Levequests tab shows the same number)");
        var local = s.NextTickUtc.ToLocalTime();
        ImGui.TextUnformatted($"Next allowances: {local:ddd HH:mm} local, {s.NextTickUtc:HH:mm} UTC (raw {s.RawNextTick})");
        if (s.TickIsFallback)
            ImGui.TextColored(Widget.Amber, "The game's timestamp looked wrong, so the 00:00 / 12:00 UTC schedule is used instead.");
        ImGui.TextUnformatted($"Grand Company: {(s.GrandCompany is >= 1 and <= 3 ? LeveData.GcNames[s.GrandCompany] : "none")} · highest combat level {s.CombatLevel}");
        ImGui.TextUnformatted(text.Levels);

        ImGui.Spacing();
        ImGui.TextUnformatted($"Leves done: {s.Done.Count} of {d.Leves.Count}");
        if (ImGui.BeginTable("done", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn("Kind");
            ImGui.TableSetupColumn("Class");
            ImGui.TableSetupColumn("Normal");
            ImGui.TableSetupColumn("(L)");
            ImGui.TableHeadersRow();
            foreach (var g in text.Done)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(g.Kind);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(g.Who);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(g.Normal);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(g.Large);
            }
            ImGui.EndTable();
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Leve unlock quests (from QuestManager.IsQuestComplete)");
        if (ImGui.BeginTable("hubs", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn("Quest");
            ImGui.TableSetupColumn("Expansion");
            ImGui.TableSetupColumn("Leves");
            ImGui.TableSetupColumn("State");
            ImGui.TableHeadersRow();
            foreach (var h in text.Hubs)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(h.Quest);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(h.Expansion);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(h.Leves);
                ImGui.TableNextColumn();
                ImGui.TextColored(h.Colour, h.State);
            }
            ImGui.EndTable();
        }

        ImGui.Spacing();
        ImGui.TextUnformatted($"In journal: {s.Journal.Count}");
        foreach (var id in s.Journal)
        {
            ImGui.PushID((int)id);
            if (d.ById.TryGetValue(id, out var l))
            {
                if (l.HasLocation && Dalamud.Interface.Components.ImGuiComponents.IconButton(Dalamud.Interface.FontAwesomeIcon.Flag))
                    plugin.FlagLevemete(l);
                ImGui.SameLine();
                ImGui.TextUnformatted($"{l.Name} · Lv {l.Level} · {l.Levemete}, {l.Place}{(s.Done.Contains(id) ? " · done before" : "")}");
            }
            else
                ImGui.TextUnformatted($"Leve {id} (not in the table)");
            ImGui.PopID();
        }
    }

    // -------------------------------------------------------------- settings

    private static readonly string[] PhaseLabels = ["Automatic (first phase with work you can do)", "1 · Unique battlecraft", "2 · Company leves",
        "3 · Tradecraft", "4 · Fieldcraft", "5 · (L) leves", "6 · Payroll gil"];

    private void DrawSettings()
    {
        var c = plugin.Config;
        var changed = false;

        ImGui.TextUnformatted("Widget");
        changed |= ImGui.Checkbox("Show the widget", ref c.ShowWidget);
        changed |= ImGui.Checkbox("Lock position and size", ref c.WidgetLocked);
        var opacity = c.WidgetOpacity;
        if (ImGui.SliderFloat("Background opacity", ref opacity, 0f, 1f))
        {
            c.WidgetOpacity = opacity;
            changed = true;
        }
        changed |= ImGui.Checkbox("Hide in duties", ref c.HideInDuty);
        changed |= ImGui.Checkbox("Hide in combat", ref c.HideInCombat);
        changed |= ImGui.Checkbox("Hide in cutscenes", ref c.HideInCutscene);
        var hours = c.CapWarningHours;
        if (ImGui.SliderInt("Warn when the cap is this many hours away", ref hours, 0, 96))
        {
            c.CapWarningHours = hours;
            changed = true;
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Plan");
        var pin = c.PinnedPhase;
        if (ImGui.Combo("Phase", ref pin, PhaseLabels, PhaseLabels.Length))
        {
            c.PinnedPhase = pin;
            changed = true;
        }

        var size = c.BatchSize;
        if (ImGui.SliderInt("Allowances per session", ref size, 1, Batcher.JournalMax))
        {
            c.BatchSize = size;
            changed = true;
        }
        changed |= ImGui.Checkbox("Show today's leves in the widget", ref c.WidgetShowBatch);
        changed |= ImGui.Checkbox("Show the buy list in the widget", ref c.WidgetShowShopping);

        ImGui.Spacing();
        ImGui.TextUnformatted("Market prices (Universalis)");
        var worlds = Worlds.ByDataCenter();
        ImGui.SetNextItemWidth(120);
        using (var dcCombo = ImRaii.Combo("Data center", c.DataCenter))
        {
            if (dcCombo)
                foreach (var name in worlds.Keys)
                    if (ImGui.Selectable(name, name == c.DataCenter) && name != c.DataCenter)
                    {
                        c.DataCenter = name;
                        // A home world on another data center makes no sense; pick this one's first world.
                        if (c.HomeWorld.Length > 0 && !worlds[name].Contains(c.HomeWorld))
                            c.HomeWorld = worlds[name].FirstOrDefault() ?? "";
                        changed = true;
                    }
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(120);
        using (var homeCombo = ImRaii.Combo("Home world", c.HomeWorld.Length > 0 ? c.HomeWorld : "(none)"))
        {
            if (homeCombo)
            {
                if (ImGui.Selectable("(none)", c.HomeWorld.Length == 0) && c.HomeWorld.Length > 0)
                {
                    c.HomeWorld = "";
                    changed = true;
                }
                foreach (var name in worlds.GetValueOrDefault(c.DataCenter) ?? new List<string>())
                    if (ImGui.Selectable(name, name == c.HomeWorld) && name != c.HomeWorld)
                    {
                        c.HomeWorld = name;
                        changed = true;
                    }
            }
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Profits use the cheapest listing on any world of the data center (or an NPC vendor when cheaper).\nThe home world's own price is shown beside it. Pick (none) to skip.");
        changed |= ImGui.Checkbox("Keep prices fresh", ref c.AutoRefreshPrices);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Re-fetches only the items whose last fetch is too old, in the background.\n" +
                             "Never starts in combat, a duty or a zone change. Every run is logged to refresh_log.jsonl in the plugin's config folder.");
        ImGui.SameLine();
        if (ImGui.Button(plugin.Prices.Running ? "Fetching..." : "Refresh all prices now") && !plugin.Prices.Running)
            plugin.RefreshPricesNow();
        if (c.AutoRefreshPrices)
        {
            ImGui.Indent();
            ImGui.SetNextItemWidth(120);
            var days = (float)c.PriceMaxAgeDays;
            if (ImGui.SliderFloat("Re-price items older than (days)", ref days, 0.5f, 7f, "%.1f"))
            {
                c.PriceMaxAgeDays = Math.Round(days, 1);
                changed = true;
            }
            ImGui.SetNextItemWidth(120);
            var hotHours = (float)c.PriceHotHours;
            if (ImGui.SliderFloat("...or for today's leves and the gil list (hours)", ref hotHours, 1f, 24f, "%.0f"))
            {
                c.PriceHotHours = Math.Round(hotHours);
                changed = true;
            }
            ImGui.Unindent();
        }
        if (plugin.Plan.Doc is { } doc)
            ImGui.TextColored(Widget.Grey, $"{doc.Rows.Count} leves priced {doc.Meta.BuiltAt?.ToLocalTime():MMM d HH:mm}. {BatchView.PriceNote(plugin)}");
        else
            ImGui.TextColored(Widget.Amber, "Reading NPC vendor prices...");

        ImGui.Spacing();
        ImGui.TextUnformatted("Allagan Tools");
        changed |= ImGui.Checkbox("Offer to update a list of leve materials you no longer need", ref c.AllaganListSync);
        ImGui.PushTextWrapPos();
        ImGui.TextColored(Widget.Grey, "Adds an \"Update Allagan Tools list\" button to the Today and Materials tabs. Each click unloads Allagan Tools " +
            "for about 10 seconds, edits its config file (InventoryTools.json) and loads it again. Allagan Tools doesn't support this, so a " +
            "future version of it could break the list. The config from before each click is kept in Leve Mammet's config folder.");
        ImGui.PopTextWrapPos();

        ImGui.Spacing();
        changed |= ImGui.Checkbox("Server info bar entry", ref c.ShowServerInfoBar);

        if (changed)
            c.Save();
    }
}
