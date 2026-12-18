using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using RancourousIvory.Theme;

namespace LeveMammet;

/// <summary>
/// Small borderless widget: allowances, time to the next +3, cap warning, and the current plan phase.
/// Left-click opens Leve Mammet; × hides it until the next allowance tick.
/// </summary>
public sealed class Widget : ThemedWindow
{
    public static readonly Vector4 Green = MammetTheme.Good;
    public static readonly Vector4 Amber = MammetTheme.Warn;
    public static readonly Vector4 Red = MammetTheme.Bad;
    public static readonly Vector4 Grey = MammetTheme.Muted;

    private const ImGuiWindowFlags BaseFlags =
        ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysAutoResize |
        ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoCollapse |
        ImGuiWindowFlags.NoDocking;

    private readonly Plugin plugin;
    private readonly MainWindow mainWindow;

    /// <summary>Hidden with × until this time (the next allowance tick).</summary>
    public DateTime? DismissedUntilUtc { get; set; }

    public Widget(Plugin plugin, MainWindow mainWindow) : base("Leves###LeveMammetWidget", BaseFlags)
    {
        this.plugin = plugin;
        this.mainWindow = mainWindow;
        IsOpen = true;
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
        Position = new Vector2(80, 420);
        PositionCondition = ImGuiCond.FirstUseEver;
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
            Flags |= ImGuiWindowFlags.NoMove;
        BgAlpha = plugin.Config.WidgetOpacity;
    }

    public override void Draw()
    {
        var s = plugin.State;
        var now = DateTime.UtcNow;
        var scale = ImGuiHelpers.GlobalScale;

        // Header: allowances, next tick, dismiss.
        var cap = s.CapAtUtc();
        var capHours = cap is { } at ? (at - now).TotalHours : 0;
        var colour = cap == null ? Red : capHours <= plugin.Config.CapWarningHours ? Amber : Green;
        ImGui.TextColored(colour, $"Leves {s.Allowances}/{GameState.AllowanceCap}");
        ImGui.SameLine();
        ImGui.TextColored(Grey, s.Allowances >= GameState.AllowanceCap ? "· capped" : $"· +3 in {Fmt.Until(now, s.NextTickUtc)}");
        ImGui.SameLine();
        if (ImGui.SmallButton("×"))
            DismissedUntilUtc = s.NextTickUtc;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Hide until the next allowances arrive. '/leve widget' turns the widget off.");

        if (cap == null)
            ImGui.TextColored(Red, "At the cap: new allowances are lost until you spend some.");
        else if (capHours <= plugin.Config.CapWarningHours)
            ImGui.TextColored(Amber, $"Cap of 100 in {Fmt.Until(now, cap.Value)}");

        if (s.Journal.Count > 0)
        {
            ImGui.TextColored(Grey, $"{s.Journal.Count} leve{(s.Journal.Count == 1 ? "" : "s")} in your journal");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(string.Join("\n", s.Journal.Select(id => plugin.Data.ById.TryGetValue(id, out var l) ? $"{l.Name} (Lv {l.Level})" : $"Leve {id}")));
        }

        ImGui.Separator();

        if (plugin.Current is not { } p)
            return;

        var title = p.Focus.Length > 0 ? $"Phase {p.Number} · {p.Focus}" : $"Phase {p.Number}";
        ImGui.TextUnformatted(title);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip($"{p.Title}\nUnlocks: {p.Unlocks}" + (p.Note.Length > 0 ? $"\n\n{p.Note}" : "") + "\n\nClick: open Leve Mammet");
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                mainWindow.IsOpen = true;
        }
        if (plugin.Config.PinnedPhase != 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(Grey, "(pinned)");
        }

        if (p.FocusTotal > 0)
            ImGui.ProgressBar((float)p.FocusDone / p.FocusTotal, new Vector2(220 * scale, 0), $"{p.FocusDone}/{p.FocusTotal}");

        var left = p.Remaining < 0 ? "" : $"{Fmt.N(p.Remaining)} allowances left in phase · ";
        ImGui.TextColored(Grey, $"{left}{p.DoableNow} doable now");

        var finished = s.FinishedSinceTick();
        if (finished > 0)
            ImGui.TextColored(Green, $"✓ {finished} finished since the last allowances");

        if (plugin.Config.WidgetShowBatch && plugin.Batch is { } batch)
        {
            ImGui.Separator();
            BatchView.Draw(plugin, batch, detailed: false);
        }
    }
}
