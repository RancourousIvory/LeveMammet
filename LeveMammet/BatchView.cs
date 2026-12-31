using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;

namespace LeveMammet;

/// <summary>
/// Draws today's batch; the widget has a compact one and the Today tab a detailed one (with gil). Drawing happens every
/// frame but the batch is only rebuilt about once a second, so the text is put together once per batch and kept.
/// </summary>
/// <param name="bagOnly">The turn-in plan from your bags: nothing to buy or craft, so no shopping or ingredients.</param>
public sealed class BatchView(Plugin plugin, bool detailed, bool bagOnly = false)
{
    private sealed record GroupText(LeveInfo Anchor, string Label, string FlagTooltip, List<RowText> Rows);

    private sealed class RowText
    {
        public required BatchRow Row { get; init; }
        public required string Title { get; init; }

        /// <summary>"×3", or "" for a single turn at the leve.</summary>
        public string Times { get; init; } = "";
        public string Item { get; init; } = "";
        public string Count { get; init; } = "";
        public string Gross { get; init; } = "";
        public string Net { get; init; } = "";
        public bool Loss { get; init; }

        /// <summary>The title as it fits <see cref="ShownWidth"/>, and the width of what follows it (widget only).</summary>
        public string Shown { get; set; } = "";
        public float ShownWidth { get; set; } = -1;
        public float ItemWidth { get; set; }

        /// <summary>Built the first time the row is hovered.</summary>
        public string? Tooltip { get; set; }
    }

    /// <summary>One buy, craft or catch line. Clicking it flags <paramref name="Flag"/> when there is one.</summary>
    private sealed record Line(string Tag, string Text, string Tooltip, VendorSpot? Flag = null);

    private static readonly List<CraftStep> NoSteps = new();
    private List<CraftStep> Steps => bagOnly ? NoSteps : plugin.BatchSteps;

    private Batch? builtFor;
    private List<CraftStep>? builtSteps;
    private List<GroupText> groups = new();
    private List<Line> shopping = new();
    private List<Line> ingredients = new();
    private string craftFirst = "";
    private string held = "";
    private string heldTooltip = "";
    private string footer = "";

    public void Draw(Batch batch)
    {
        if (batch.IsEmpty)
        {
            if (batch.Note.Length > 0)
                ImGui.TextColored(Widget.Grey, batch.Note);
            return;
        }
        if (!ReferenceEquals(batch, builtFor) || !ReferenceEquals(Steps, builtSteps))
            Build(batch, Steps);

        var scale = ImGuiHelpers.GlobalScale;
        foreach (var g in groups)
        {
            ImGui.PushID(g.Label);
            if (g.Anchor.HasLocation)
            {
                if (ImGuiComponents.IconButton(FontAwesomeIcon.Flag))
                    plugin.FlagLevemete(g.Anchor);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(g.FlagTooltip);
                ImGui.SameLine();
            }
            ImGui.TextUnformatted(g.Label);

            foreach (var r in g.Rows)
            {
                ImGui.PushID((int)r.Row.Leve.Id);
                ImGui.Indent(10 * scale);
                ImGui.TextColored(r.Row.State == RowState.InJournal ? Widget.Amber : Widget.Grey, "●");
                ImGui.SameLine();
                ImGui.PushTextWrapPos(-1);  // a row stays on one line
                if (detailed)
                {
                    ImGui.TextUnformatted(r.Title);
                    ImGui.SameLine(360 * scale);
                }
                else
                    DrawFittedTitle(r, 280 * scale);
                DrawItem(r);
                if (r.Gross.Length > 0)
                {
                    ImGui.SameLine(560 * scale);
                    ImGui.TextColored(Widget.Grey, r.Gross);
                    ImGui.SameLine(650 * scale);
                    ImGui.TextColored(r.Loss ? Widget.Red : Widget.Green, r.Net);
                }
                ImGui.PopTextWrapPos();
                ImGui.Unindent(10 * scale);
                DrawRowTooltip(r);
                ImGui.PopID();
            }
            ImGui.PopID();
        }

        var showShopping = detailed || plugin.Config.WidgetShowShopping;
        if (shopping.Count > 0 && showShopping)
        {
            ImGui.Spacing();
            ImGui.PushTextWrapPos(0);
            foreach (var l in shopping)
                DrawLine(l);
            ImGui.PopTextWrapPos();
        }
        if (builtSteps is { Count: > 0 } && showShopping)
            DrawIngredients();

        if (detailed)
        {
            ImGui.Spacing();
            ImGui.TextColored(Widget.Grey, footer);
        }
    }

    /// <summary>
    /// The widget's title column: up to <paramref name="column"/> wide, less when the widget is narrower, so the item
    /// and count stay in view. A title that doesn't fit is cut short with "…"; the tooltip has all of it.
    /// </summary>
    private static void DrawFittedTitle(RowText r, float column)
    {
        var start = ImGui.GetCursorPosX();
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var right = start + ImGui.GetContentRegionAvail().X;
        if (r.ShownWidth < 0)
            r.ItemWidth = new[] { r.Times, r.Item, r.Count }.Where(t => t.Length > 0).Sum(t => ImGui.CalcTextSize(t).X + gap);
        column = Math.Max(Math.Min(column, right - r.ItemWidth), start + gap);
        var room = column - gap - start;
        if (r.ShownWidth != room)
        {
            r.ShownWidth = room;
            r.Shown = Fit(r.Title, room, t => ImGui.CalcTextSize(t).X);
        }
        ImGui.TextUnformatted(r.Shown);
        ImGui.SameLine(column);
    }

    /// <summary>The longest start of <paramref name="text"/> that fits, ending in "…" when something was cut.</summary>
    private static string Fit(string text, float room, Func<string, float> width)
    {
        if (width(text) <= room)
            return text;
        int lo = 0, hi = text.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (width(text[..mid].TrimEnd() + "…") <= room)
                lo = mid;
            else
                hi = mid - 1;
        }
        return text[..lo].TrimEnd() + "…";
    }

    /// <summary>"HQ ×3  1/3", "craft it", "×6 repeats", or nothing for leves without an item.</summary>
    private static void DrawItem(RowText r)
    {
        if (r.Times.Length > 0)
        {
            ImGui.TextColored(Widget.Grey, r.Times);
            ImGui.SameLine();
        }
        if (r.Item.Length > 0)
            ImGui.TextColored(Widget.Grey, r.Item);
        if (r.Count.Length > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(r.Row.Short || r.Row.Ready is { Missing: > 0 } ? Widget.Amber : Widget.Green, r.Count);
        }
    }

    private void DrawLine(Line l)
    {
        ImGui.TextColored(Widget.Amber, l.Tag);
        ImGui.SameLine();
        ImGui.TextUnformatted(l.Text);
        if (l.Flag is { } spot && ImGui.IsItemClicked())
            plugin.FlagVendor(spot);
        if (l.Tooltip.Length > 0 && ImGui.IsItemHovered())
            ImGui.SetTooltip(l.Tooltip);
    }

    /// <summary>
    /// What the crafted turn-ins take, for every crafted line together: ingredients to buy (market or vendor),
    /// intermediates to craft first, and what comes out of your bags (free).
    /// </summary>
    private void DrawIngredients()
    {
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Widget.Grey, "For crafting:");
        ImGui.Indent(10 * ImGuiHelpers.GlobalScale);
        foreach (var l in ingredients)
            DrawLine(l);
        if (craftFirst.Length > 0)
        {
            ImGui.TextColored(Widget.Amber, "Craft first");
            ImGui.SameLine();
            ImGui.TextUnformatted(craftFirst);
        }
        if (held.Length > 0)
        {
            ImGui.TextColored(Widget.Grey, held);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(heldTooltip);
        }
        ImGui.Unindent(10 * ImGuiHelpers.GlobalScale);
        ImGui.PopTextWrapPos();
    }

    // ---------------------------------------------------------------- text

    private void Build(Batch batch, List<CraftStep> steps)
    {
        builtFor = batch;
        builtSteps = steps;
        groups = batch.Groups.Select(g => new GroupText(g.Anchor, g.Label, $"Flag {g.Anchor.Levemete} on the map",
            g.Rows.Select(BuildRow).ToList())).ToList();
        var note = PriceNote(plugin);
        shopping = batch.Shopping.Select(s => BuildShopping(s, note)).ToList();
        BuildIngredients(steps);
        footer = detailed ? $"Batch: {Fmt.N(batch.Gross)} gil toward Payroll, net {Fmt.N(batch.Net)} after buying items. {note}" : "";
    }

    private RowText BuildRow(BatchRow r)
    {
        var p = r.Plan;
        string item = "", count = "", gross = "", net = "";
        var loss = false;
        if (r.Ready is { } t)
        {
            // What you hand over, not what the gil plan would buy or craft.
            return new RowText
            {
                Row = r, Title = $"Lv {r.Leve.Level,3}  {r.Leve.Name}{(r.Leve.Large ? " (L)" : "")}",
                Item = $"{LeveData.Abbr(r.Leve.ClassJobId)} {t.Quality}", // Short enough to stay clear of the gil column.
                Count = t.More > 0 ? $"{t.Times}/{t.Times + t.Missing}, {t.More} short" : (t.Fetch.Length > 0 ? "fetch" : "in bag") + (t.Times > 1 ? $" {t.Times}/{t.Times}" : ""),
                Gross = detailed ? $"{Fmt.N(t.Gil)} gil" : "", Net = detailed ? (t.Xp > 0 ? $"{t.Xp:N0} XP" : "max level") : "",
            };
        }
        if (p is { HasItem: true })
        {
            item = (r.Leve.ClassJobId != 0 ? LeveData.Abbr(r.Leve.ClassJobId) + " " : "") + $"{(p.Hq ? "HQ" : "NQ")} ×{r.Need}" + (p.CraftIt ? " craft" : "");
            count = $"{Math.Min(r.Have, r.Need)}/{r.Need}";
        }
        else if (p == null && r.Leve.Kind == LeveKind.Trade)
            item = "not in plan";
        if (detailed && p != null)
        {
            var n = (p.Net ?? 0) * r.Times;
            loss = n < 0;
            gross = $"{Fmt.N((p.Gross ?? 0) * r.Times)} gil";
            net = $"net {(loss ? "−" : "+")}{Fmt.N(Math.Abs(n))}";
        }
        return new RowText
        {
            Row = r, Title = $"Lv {r.Leve.Level,3}  {r.Leve.Name}{(r.Leve.Large ? " (L)" : "")}",
            Times = r.Times > 1 ? $"×{r.Times}" : "", Item = item, Count = count, Gross = gross, Net = net, Loss = loss,
        };
    }

    private Line BuildShopping(ShoppingLine s, string note)
    {
        var what = $"{s.Short}× {(s.Hq ? "HQ " : "")}{s.Item}";
        switch (s.Action)
        {
            case ItemAction.Buy when s.FromVendor:
                var spots = plugin.Vendors?.For(s.ItemId) ?? [];
                const string cheaper = "Sold by an NPC vendor for less than the market (vendors sell NQ)";
                return new Line("Vendor", what + (s.UnitCost is { } vu ? $"  {Fmt.N(vu)} each" : "") + FirstSpot(spots),
                    (spots.Count == 0 ? cheaper + "." : $"{cheaper}:\n{SpotList(spots)}") + "\n\n" + note, FlagFor(spots));
            case ItemAction.Buy:
                return new Line("Buy", what + (s.UnitCost is { } u ? $"  ≈ {Fmt.N(u)} each" : "") + Where(s.World, s.HomeCost) + Listed(s.Uploaded)
                                       + (s.VendorPrice is { } vp ? $" · vendor {Fmt.N(vp)}" : ""), note);
            case ItemAction.Craft:
                return new Line("Craft", what + (s.UnitCost is { } cu ? $"  ≈ {Fmt.N(cu)} each in ingredients" : "")
                                         + (s.BuyUnitCost is { } bu ? $" · buying {Fmt.N(bu)}" : ""), note);
            default:
                return new Line("Catch", what, note);
        }
    }

    private void BuildIngredients(List<CraftStep> all)
    {
        ingredients = new();
        var steps = all.Where(s => s.Depth > 0).ToList();
        foreach (var g in steps.Where(s => s.How is "market" or "vendor").GroupBy(s => (s.Item, s.How)).OrderBy(g => g.Key.How))
        {
            var qty = g.Sum(s => s.Qty);
            var unit = Fmt.N((int)Math.Round(g.Sum(s => s.Cost) / Math.Max(qty, 1)));
            var name = plugin.Recipes.Name(g.Key.Item);
            if (g.Key.How == "vendor")
            {
                var spots = plugin.Vendors?.For(g.Key.Item) ?? [];
                ingredients.Add(new Line("Vendor", $"{qty}× {name}  {unit} each" + FirstSpot(spots),
                    spots.Count > 0 ? SpotList(spots) : "", FlagFor(spots)));
            }
            else
            {
                var world = g.Select(s => s.World).FirstOrDefault(w => w != null);
                ingredients.Add(new Line("Buy", $"{qty}× {name}  ≈ {unit} each" + (world != null ? $" on {world}" : ""), ""));
            }
        }
        craftFirst = string.Join(", ", steps.Where(s => s.How == "craft").GroupBy(s => s.Item)
            .Select(g => $"{g.Sum(s => s.Qty)}× {plugin.Recipes.Name(g.Key)}"));
        var free = steps.Where(s => s.How == "held").GroupBy(s => s.Item)
            .Select(g => (Name: plugin.Recipes.Name(g.Key), Qty: g.Sum(s => s.Qty))).ToList();
        held = free.Count > 0 ? $"From what you hold (free): {free.Sum(h => h.Qty)} items, {free.Count} kinds" : "";
        heldTooltip = string.Join("\n", free.OrderBy(h => h.Name).Select(h => $"{h.Qty}× {h.Name}"));
    }

    private static string FirstSpot(IReadOnlyList<VendorSpot> spots) =>
        spots.Count > 0 ? $" · {spots[0].Npc}" + (spots[0].HasLocation ? $", {spots[0].Place}" : "") : "";

    private static string SpotList(IReadOnlyList<VendorSpot> spots) =>
        string.Join("\n", spots.Take(8)) + (spots.Count > 8 ? $"\n... and {spots.Count - 8} more" : "")
        + (spots[0].HasLocation ? "\n\nClick to flag the first on the map." : "");

    private static VendorSpot? FlagFor(IReadOnlyList<VendorSpot> spots) =>
        spots.Count > 0 && spots[0].HasLocation ? spots[0] : null;

    /// <summary>" on Jenova · Siren 1,200": where the cheapest listing is, and your home world's price.</summary>
    private string Where(string? world, int? homeCost)
    {
        var home = plugin.Plan.Doc?.Meta.Home ?? "";
        var s = string.IsNullOrEmpty(world) ? "" : $" on {world}";
        if (home.Length > 0 && world != home)
            s += homeCost is { } h ? $" · {home} {Fmt.N(h)}" : $" · none on {home}";
        return s;
    }

    private void DrawRowTooltip(RowText row)
    {
        var left = ImGui.GetWindowPos().X;
        var min = ImGui.GetItemRectMin() with { X = left };
        var max = ImGui.GetItemRectMax() with { X = left + ImGui.GetWindowWidth() };
        if (!ImGui.IsMouseHoveringRect(min, max) || ImGui.IsAnyItemHovered())
            return;
        ImGui.SetTooltip(row.Tooltip ??= RowTooltip(row.Row));
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            plugin.ToggleSkip(row.Row.Leve.Id);
    }

    private string RowTooltip(BatchRow r)
    {
        var l = r.Leve;
        var who = l.ClassJobId != 0 ? plugin.Data.ClassName(l.ClassJobId) : l.GrandCompany != 0 ? LeveData.GcNames[l.GrandCompany] : "Battlecraft";
        var text = $"{l.Name}\n{who} Lv {l.Level} · {(l.GiverKnown ? "from " : "hand in to ")}{l.Levemete}, {l.Place} ({l.X:0.0}, {l.Y:0.0})"
                   + (l.TurnInNpc.Length > 0 ? $"\nHand in to {l.TurnInNpc}, {l.TurnInPlace}" : "")
                   + (r.State == RowState.InJournal ? "\nIn your journal" : "");
        if (r.Ready is { } t)
            text += $"\n\nReady: hand in {t.Quality} {l.TurnInName}" +
                    (t.MaxTimes > 1 ? $" ({t.Times} of the {t.MaxTimes} turn-ins it allows)" : "") +
                    (t.Missing > 0 ? $"\n{t.More} more {(t.MoreHq ? "HQ " : "")}would fill the other {t.Missing}. Handing in now gives those up." : "") +
                    (t.Fetch.Length > 0 ? $"\nFetch first from {t.Fetch}" : "") +
                    $"\nPays {Fmt.N(t.Gil)} gil and {(t.Xp > 0 ? $"{t.Xp:N0} XP" : "no XP (at the level cap)")}";
        else if (r.Plan is { } p)
        {
            text += $"\n\n{Fmt.N(p.Gil)} gil per turn-in";
            if (p.HasItem)
            {
                text += $"\nTurn in {p.Qty}× {(p.Hq ? "HQ " : "")}{p.Item}" + (p.ExtraTurnIns > 0 ? $", {1 + p.ExtraTurnIns} times" : "");
                if (p.Crafted && p.UnitCost is { } cu)
                    text += $"\nCraft it: ≈ {Fmt.N(cu)} each in bought ingredients" +
                            (p.HeldUsed is > 0 ? $" ({p.HeldUsed} held items used, counted free)" : "") +
                            (p.BuyUnitCost is { } bu ? $"\nBuying it: {Fmt.N(bu)} each" : "\nNot for sale on the market or at a vendor");
                else if (p.FromVendor && p.UnitCost is { } vu)
                    text += $"\nNPC vendor {Fmt.N(vu)} each (cheaper than the market)" +
                            (plugin.Vendors?.For(p.ItemId ?? 0) is { Count: > 0 } sp ? $": {sp[0]}" + (sp.Count > 1 ? $" and {sp.Count - 1} more" : "") : "");
                else if (p.UnitCost is { } u)
                    text += $"\nMarket ≈ {Fmt.N(u)} each" + Where(p.BuyWorld, p.HomeUnitCost) + (p.Velocity is { } v ? $", {v:0.#} sold a day" : "") + Listed(p.Uploaded)
                            + (p.VendorPrice is { } vp ? $"\nAn NPC vendor sells it NQ for {Fmt.N(vp)}" : "");
                if (!p.Crafted && p.CraftUnitCost is { } ccu)
                    text += $"\nCrafting it: ≈ {Fmt.N(ccu)} each in ingredients (buying is cheaper)";
                else if (p.CraftIt && !p.Crafted)
                    text += "\nCraft it: the market price is far above the reward.";
                text += $"\nYou carry {r.Have}" + (plugin.Rolls.SetAside.TryGetValue(r.Leve.TurnInItem, out var kept) ? $" ({kept} more set aside for orchestrion rolls)" : "");
            }
            if (p.Gross is { } g && p.Net is { } n)
                text += $"\nPayroll gil {Fmt.N(g)}, net {Fmt.N(n)}" + (r.Times > 1 ? " per allowance" : "");
        }
        if (plugin.ListedItemsFor(l.Id) is { Length: > 0 } listed)
            text += $"\n\nOn your \"use first\" list: {listed}";
        text += "\n\nRight-click: skip until the next allowances";
        return text;
    }

    public static string PriceNote(Plugin plugin)
    {
        var m = plugin.Plan.Doc?.Meta;
        if (m?.PricesAt is not { } at)
            return "No price data.";
        var r = plugin.Prices;
        var s = $"Prices as of {at.ToLocalTime():MMM d HH:mm}" +
                (m.PricesNewest is { } n && (n - at).TotalHours >= 1 ? $" (today's items {n.ToLocalTime():MMM d HH:mm})" : "") +
                $", {m.DataCenter}{(m.Home.Length > 0 ? " and " + m.Home : "")}.";
        if (!plugin.Config.AutoRefreshPrices)
            return s + ((DateTimeOffset.UtcNow - at).TotalDays >= plugin.Config.PriceMaxAgeDays ? " Old: automatic refresh is off." : "");
        if (r.Running)
            return s + " Refreshing now...";
        if (r.Age is { Due: true } a)
            s += $" {a.Stale} stale{(a.HotStale > 0 ? $" ({a.HotStale} for today)" : "")}" + (r.Waiting.Length > 0 ? $", {r.Waiting}." : ".");
        if (r.LastRunAt is { } last)
            s += $" Last refresh {last.ToLocalTime():HH:mm}: {r.LastResult}.";
        return s;
    }

    /// <summary>"listed 6 days ago" when the item's market data is over a day old on Universalis.</summary>
    public static string Listed(long? uploaded) =>
        uploaded is { } u && DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(u) > TimeSpan.FromDays(1)
            ? $", market data uploaded {Fmt.Ago(u)}" : "";
}
