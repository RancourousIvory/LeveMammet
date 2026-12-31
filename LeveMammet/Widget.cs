using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.Windowing;
using RancourousIvory.Theme;

namespace LeveMammet;

/// <summary>
/// Small borderless widget: allowances, time to the next +3, cap warning, and the current plan phase.
/// Left-click opens Leve Mammet; × hides it until the next allowance tick. Drag an edge or corner to resize it: long
/// lines wrap to the width, and it scrolls when it is too short.
/// </summary>
public sealed class Widget : ThemedWindow
{
    public static readonly Vector4 Green = MammetTheme.Good;
    public static readonly Vector4 Amber = MammetTheme.Warn;
    public static readonly Vector4 Red = MammetTheme.Bad;
    public static readonly Vector4 Grey = MammetTheme.Muted;

    private const ImGuiWindowFlags BaseFlags =
        ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav |
        ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoDocking;

    private readonly Plugin plugin;
    private readonly MainWindow mainWindow;
    private readonly BatchView batchView;

    /// <summary>The widget's own lines, put together once per read of the game (about once a second), not every frame.</summary>
    private sealed record Lines(Vector4 HeaderColour, string Header, string Tick, string Cap, string Journal,
        string JournalTooltip, string Title, string TitleTooltip, float Progress, string ProgressText, string Left, string Finished);

    private Lines? lines;
    private DateTime linesFor;

    /// <summary>Hidden with × until this time (the next allowance tick).</summary>
    public DateTime? DismissedUntilUtc { get; set; }

    public Widget(Plugin plugin, MainWindow mainWindow) : base("Leves###LeveMammetWidget", BaseFlags)
    {
        this.plugin = plugin;
        this.mainWindow = mainWindow;
        batchView = new BatchView(plugin, detailed: false);
        IsOpen = true;
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
        Position = new Vector2(80, 420);
        PositionCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(250, 80), MaximumSize = new Vector2(2000, 2000) };
    }

    public override bool DrawConditions()
    {
        var c = plugin.Config;
        if (!c.ShowWidget || !Plugin.ClientState.IsLoggedIn || !plugin.State.Valid)
            return false;
        if (DismissedUntilUtc is { } until && DateTime.UtcNow < until)
            return false;

        var cond = Plugin.Condition;
        if (c.HideInDuty && (cond[ConditionFlag.BoundByDuty] || cond[ConditionFlag.BoundByDuty56] || cond[ConditionFlag.BoundByDuty95]))
            return false;
        if (c.HideInCombat && cond[ConditionFlag.InCombat])
            return false;
        if (c.HideInCutscene && (cond[ConditionFlag.OccupiedInCutSceneEvent] || cond[ConditionFlag.WatchingCutscene] || cond[ConditionFlag.WatchingCutscene78]))
            return false;
        return true;
    }

    public override void PreDraw()
    {
        base.PreDraw();
        Flags = BaseFlags;
        if (plugin.Config.WidgetLocked)
            Flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize;
        // Only once: after that the game remembers the size it is dragged to.
        Size = plugin.Config.WidgetSized ? null : new Vector2(400, plugin.Config.WidgetShowBatch ? 360 : 150);
        SizeCondition = ImGuiCond.Always;
        BgAlpha = plugin.Config.WidgetOpacity;
    }

    private Lines BuildLines()
    {
        var s = plugin.State;
        var now = DateTime.UtcNow;
        var cap = s.CapAtUtc();
        var near = cap is { } at && (at - now).TotalHours <= plugin.Config.CapWarningHours;
        var finished = s.FinishedSinceTick();
        string title = "", tooltip = "", progress = "", left = "";
        var fraction = 0f;
        if (plugin.Current is { } p)
        {
            title = p.Focus.Length > 0 ? $"Phase {p.Number} · {p.Focus}" : $"Phase {p.Number}";
            tooltip = $"{p.Title}\nUnlocks: {p.Unlocks}" + (p.Note.Length > 0 ? $"\n\n{p.Note}" : "") + "\n\nClick: open Leve Mammet";
            if (p.FocusTotal > 0)
                (fraction, progress) = ((float)p.FocusDone / p.FocusTotal, $"{p.FocusDone}/{p.FocusTotal}");
            left = (p.Remaining < 0 ? "" : $"{Fmt.N(p.Remaining)} allowances left in phase · ") + $"{p.DoableNow} doable now";
        }
        return new Lines(
            cap == null ? Red : near ? Amber : Green,
            $"Leves {s.Allowances}/{GameState.AllowanceCap}",
            s.Allowances >= GameState.AllowanceCap ? "· capped" : $"· +3 in {Fmt.Until(now, s.NextTickUtc)}",
            cap == null ? "At the cap: new allowances are lost until you spend some." : near ? $"Cap of 100 in {Fmt.Until(now, cap.Value)}" : "",
            s.Journal.Count > 0 ? $"{s.Journal.Count} leve{(s.Journal.Count == 1 ? "" : "s")} in your journal" : "",
            string.Join("\n", s.Journal.Select(id => plugin.Data.ById.TryGetValue(id, out var l) ? $"{l.Name} (Lv {l.Level})" : $"Leve {id}")),
            title, tooltip, fraction, progress, left,
            finished > 0 ? $"✓ {finished} finished since the last allowances" : "");
    }

    public override void Draw()
    {
        if (!plugin.Config.WidgetSized)
        {
            plugin.Config.WidgetSized = true;
            plugin.Config.Save();
        }
        ImGui.PushTextWrapPos(0);  // wrap at the window's edge
        DrawContents();
        ImGui.PopTextWrapPos();
    }

    private void DrawContents()
    {
        if (lines == null || linesFor != plugin.State.ReadUtc)
        {
            linesFor = plugin.State.ReadUtc;
            lines = BuildLines();
        }
        var t = lines;

        // Header: allowances, next tick, dismiss.
        ImGui.TextColored(t.HeaderColour, t.Header);
        ImGui.SameLine();
        ImGui.TextColored(Grey, t.Tick);
        ImGui.SameLine();
        if (ImGui.SmallButton("×"))
            DismissedUntilUtc = plugin.State.NextTickUtc;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Hide until the next allowances arrive. '/leve widget' turns the widget off.");

        if (t.Cap.Length > 0)
            ImGui.TextColored(t.HeaderColour, t.Cap);  // red at the cap, amber near it, like the header

        if (t.Journal.Length > 0)
        {
            ImGui.TextColored(Grey, t.Journal);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(t.JournalTooltip);
        }

        ImGui.Separator();

        if (t.Title.Length == 0)
            return;

        ImGui.TextUnformatted(t.Title);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(t.TitleTooltip);
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                mainWindow.IsOpen = true;
        }
        if (plugin.Config.PinnedPhase != 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(Grey, "(pinned)");
        }

        if (t.ProgressText.Length > 0)
            ImGui.ProgressBar(t.Progress, new Vector2(-1, 0), t.ProgressText);
        ImGui.TextColored(Grey, t.Left);
        if (t.Finished.Length > 0)
            ImGui.TextColored(Green, t.Finished);

        if (plugin.Config.WidgetShowBatch && plugin.Batch is { } batch)
        {
            ImGui.Separator();
            if (batch.Rows.Any(r => r.Leve.Kind == LeveKind.Trade))
                DrawArtisanButton();
            batchView.Draw(batch);
        }
    }

    private ArtisanLists.Result? artisanResult;
    private DateTime artisanUntil;

    /// <summary>Above the leves, so it stays in view when the widget is short. The result shows for a while under it.</summary>
    private void DrawArtisanButton()
    {
        if (ImGui.Button("Make Artisan list"))
        {
            artisanResult = plugin.SendTodayToArtisan();
            artisanUntil = DateTime.UtcNow.AddSeconds(20);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Makes a crafting list in Artisan for today's tradecraft leves, prerequisites first.\n" +
                             "Nothing to copy or import. Ingredients cheaper to buy are left out: they're on the buy list.\n" +
                             "The next time you open Artisan's lists, it may ask whether to keep the list's settings.");
        if (artisanResult is { } r && DateTime.UtcNow < artisanUntil)
            ImGui.TextColored(r.Ok ? Green : Amber, r.Message);
    }
}
