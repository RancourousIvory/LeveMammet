using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;

namespace LeveMammet;

/// <summary>Draws today's batch; shared by the widget (compact) and the Today tab (with gil).</summary>
public static class BatchView
{
    public static void Draw(Plugin plugin, Batch batch, bool detailed)
    {
        var scale = ImGuiHelpers.GlobalScale;
        if (batch.IsEmpty)
        {
            if (batch.Note.Length > 0)
                ImGui.TextColored(Widget.Grey, batch.Note);
            return;
        }

        foreach (var g in batch.Groups)
        {
            ImGui.PushID(g.Label);
            if (g.Anchor.HasLocation)
            {
                if (ImGuiComponents.IconButton(FontAwesomeIcon.Flag))
                    plugin.FlagLevemete(g.Anchor);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"Flag {g.Anchor.Levemete} on the map");
                ImGui.SameLine();
            }
            ImGui.TextUnformatted(g.Label);

            foreach (var r in g.Rows)
            {
                ImGui.PushID((int)r.Leve.Id);
                ImGui.Indent(10 * scale);
                var held = r.State == RowState.InJournal;
                ImGui.TextColored(held ? Widget.Amber : Widget.Grey, "●");
                ImGui.SameLine();
                ImGui.TextUnformatted($"Lv {r.Leve.Level,3}  {r.Leve.Name}{(r.Leve.Large ? " (L)" : "")}");
                ImGui.SameLine(detailed ? 360 * scale : 280 * scale);
                DrawItem(r);
                if (detailed && r.Plan != null)
                {
                    ImGui.SameLine(560 * scale);
                    ImGui.TextColored(Widget.Grey, $"{Fmt.N((r.Plan.Gross ?? 0) * r.Times)} gil");
                    ImGui.SameLine(650 * scale);
                    var net = (r.Plan.Net ?? 0) * r.Times;
                    ImGui.TextColored(net >= 0 ? Widget.Green : Widget.Red, $"net {(net >= 0 ? "+" : "−")}{Fmt.N(Math.Abs(net))}");
                }
                ImGui.Unindent(10 * scale);
                RowTooltip(plugin, r);
                ImGui.PopID();
            }
            ImGui.PopID();
        }

        if (batch.Shopping.Count > 0 && (detailed || plugin.Config.WidgetShowShopping))
        {
            ImGui.Spacing();
            foreach (var s in batch.Shopping)
            {
                var what = $"{s.Short}× {(s.Hq ? "HQ " : "")}{s.Item}";
                switch (s.Action)
                {
                    case ItemAction.Buy when s.FromVendor:
                        ImGui.TextColored(Widget.Amber, "Vendor");
                        ImGui.SameLine();
                        var spots = plugin.Vendors?.For(s.ItemId) ?? [];
                        ImGui.TextUnformatted(what + (s.UnitCost is { } vu ? $"  {Fmt.N(vu)} each" : "") +
                                              (spots.Count > 0 ? $" · {spots[0].Npc}" + (spots[0].HasLocation ? $", {spots[0].Place}" : "") : ""));
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip(spots.Count == 0 ? "Sold by an NPC vendor for less than the market (vendors sell NQ)."
                                : "Sold by an NPC vendor for less than the market (vendors sell NQ):\n" + string.Join("\n", spots.Take(8)) +
                                  (spots.Count > 8 ? $"\n... and {spots.Count - 8} more" : "") + (spots[0].HasLocation ? "\n\nClick to flag the first on the map." : ""));
                        if (spots.Count > 0 && spots[0].HasLocation && ImGui.IsItemClicked())
                            plugin.FlagVendor(spots[0]);
                        break;
                    case ItemAction.Buy:
                        ImGui.TextColored(Widget.Amber, "Buy");
                        ImGui.SameLine();
                        ImGui.TextUnformatted(what + (s.UnitCost is { } u ? $"  ≈ {Fmt.N(u)} each" : "") + Where(plugin, s.World, s.HomeCost) + Listed(s.Uploaded)
                                              + (s.VendorPrice is { } vp ? $" · vendor {Fmt.N(vp)}" : ""));
                        break;
                    case ItemAction.Craft:
                        ImGui.TextColored(Widget.Amber, "Craft");
                        ImGui.SameLine();
                        ImGui.TextUnformatted(what + (s.UnitCost is { } cu ? $"  ≈ {Fmt.N(cu)} each in ingredients" : "")
                                              + (s.BuyUnitCost is { } bu ? $" · buying {Fmt.N(bu)}" : ""));
                        break;
                    default:
                        ImGui.TextColored(Widget.Amber, "Catch");
                        ImGui.SameLine();
                        ImGui.TextUnformatted(what);
                        break;
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(PriceNote(plugin));
            }
        }

        if (plugin.BatchSteps.Count > 0 && (detailed || plugin.Config.WidgetShowShopping))
            DrawIngredients(plugin);

        if (detailed)
        {
            ImGui.Spacing();
            ImGui.TextColored(Widget.Grey,
                $"Batch: {Fmt.N(batch.Gross)} gil toward Payroll, net {Fmt.N(batch.Net)} after buying items. {PriceNote(plugin)}");
        }
    }

    /// <summary>
    /// What the crafted turn-ins take, for every crafted line together: ingredients to buy (market or vendor),
    /// intermediates to craft first, and what comes out of your bags (free).
    /// </summary>
    private static void DrawIngredients(Plugin plugin)
    {
        var steps = plugin.BatchSteps.Where(s => s.Depth > 0).ToList();
        ImGui.TextColored(Widget.Grey, "For crafting:");
        ImGui.Indent(10 * ImGuiHelpers.GlobalScale);
        foreach (var g in steps.Where(s => s.How is "market" or "vendor").GroupBy(s => (s.Item, s.How)).OrderBy(g => g.Key.How))
        {
            var qty = g.Sum(s => s.Qty);
            var unit = g.Sum(s => s.Cost) / Math.Max(qty, 1);
            var name = plugin.Recipes.Name(g.Key.Item);
            if (g.Key.How == "vendor")
            {
                ImGui.TextColored(Widget.Amber, "Vendor");
                ImGui.SameLine();
                var spots = plugin.Vendors?.For(g.Key.Item) ?? [];
                ImGui.TextUnformatted($"{qty}× {name}  {Fmt.N((int)Math.Round(unit))} each" +
                                      (spots.Count > 0 ? $" · {spots[0].Npc}" + (spots[0].HasLocation ? $", {spots[0].Place}" : "") : ""));
                if (spots.Count > 0 && spots[0].HasLocation && ImGui.IsItemClicked())
                    plugin.FlagVendor(spots[0]);
                if (ImGui.IsItemHovered() && spots.Count > 0)
                    ImGui.SetTooltip(string.Join("\n", spots.Take(8)) + (spots[0].HasLocation ? "\n\nClick to flag the first on the map." : ""));
            }
            else
            {
                ImGui.TextColored(Widget.Amber, "Buy");
                ImGui.SameLine();
                var world = g.Select(s => s.World).FirstOrDefault(w => w != null);
                ImGui.TextUnformatted($"{qty}× {name}  ≈ {Fmt.N((int)Math.Round(unit))} each" + (world != null ? $" on {world}" : ""));
            }
        }
        var inter = steps.Where(s => s.How == "craft").GroupBy(s => s.Item).ToList();
        if (inter.Count > 0)
        {
            ImGui.TextColored(Widget.Amber, "Craft first");
            ImGui.SameLine();
            ImGui.TextUnformatted(string.Join(", ", inter.Select(g => $"{g.Sum(s => s.Qty)}× {plugin.Recipes.Name(g.Key)}")));
        }
        var held = steps.Where(s => s.How == "held").GroupBy(s => s.Item).Select(g => (Name: plugin.Recipes.Name(g.Key), Qty: g.Sum(s => s.Qty))).ToList();
        if (held.Count > 0)
        {
            ImGui.TextColored(Widget.Grey, $"From what you hold (free): {held.Sum(h => h.Qty)} items, {held.Count} kinds");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(string.Join("\n", held.OrderBy(h => h.Name).Select(h => $"{h.Qty}× {h.Name}")));
        }
        ImGui.Unindent(10 * ImGuiHelpers.GlobalScale);
    }

    /// <summary>" on Jenova · Siren 1,200": where the cheapest listing is, and your home world's price.</summary>
    private static string Where(Plugin plugin, string? world, int? homeCost)
    {
        var home = plugin.Plan.Doc?.Meta.Home ?? "";
        var s = string.IsNullOrEmpty(world) ? "" : $" on {world}";
        if (home.Length > 0 && world != home)
            s += homeCost is { } h ? $" · {home} {Fmt.N(h)}" : $" · none on {home}";
        return s;
    }

    /// <summary>"HQ ×3  1/3", "craft it", "×6 repeats", or nothing for leves without an item.</summary>
    private static void DrawItem(BatchRow r)
    {
        var p = r.Plan;
        if (r.Times > 1)
        {
            ImGui.TextColored(Widget.Grey, $"×{r.Times}");
            ImGui.SameLine();
        }
        if (p is not { HasItem: true })
        {
            if (p == null && r.Leve.Kind == LeveKind.Trade)
                ImGui.TextColored(Widget.Grey, "not in plan");
            return;
        }
        var label = (r.Leve.ClassJobId != 0 ? LeveData.Abbr(r.Leve.ClassJobId) + " " : "") + $"{(p.Hq ? "HQ" : "NQ")} ×{r.Need}";
        if (p.CraftIt)
            label += " craft";
        ImGui.TextColored(Widget.Grey, label);
        ImGui.SameLine();
        ImGui.TextColored(r.Short ? Widget.Amber : Widget.Green, $"{Math.Min(r.Have, r.Need)}/{r.Need}");
    }

    private static void RowTooltip(Plugin plugin, BatchRow r)
    {
        var min = ImGui.GetItemRectMin() with { X = ImGui.GetWindowPos().X };
        var max = ImGui.GetItemRectMax() with { X = ImGui.GetWindowPos().X + ImGui.GetWindowWidth() };
        if (!ImGui.IsMouseHoveringRect(min, max) || ImGui.IsAnyItemHovered())
            return;

        var l = r.Leve;
        var who = l.ClassJobId != 0 ? plugin.Data.ClassName(l.ClassJobId) : l.GrandCompany != 0 ? LeveData.GcNames[l.GrandCompany] : "Battlecraft";
        var text = $"{l.Name}\n{who} Lv {l.Level} · {(l.GiverKnown ? "from " : "hand in to ")}{l.Levemete}, {l.Place} ({l.X:0.0}, {l.Y:0.0})"
                   + (l.TurnInNpc.Length > 0 ? $"\nHand in to {l.TurnInNpc}, {l.TurnInPlace}" : "")
                   + (r.State == RowState.InJournal ? "\nIn your journal" : "");
        if (r.Plan is { } p)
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
                    text += $"\nMarket ≈ {Fmt.N(u)} each" + Where(plugin, p.BuyWorld, p.HomeUnitCost) + (p.Velocity is { } v ? $", {v:0.#} sold a day" : "") + Listed(p.Uploaded)
                            + (p.VendorPrice is { } vp ? $"\nAn NPC vendor sells it NQ for {Fmt.N(vp)}" : "");
                if (!p.Crafted && p.CraftUnitCost is { } ccu)
                    text += $"\nCrafting it: ≈ {Fmt.N(ccu)} each in ingredients (buying is cheaper)";
                else if (p.CraftIt && !p.Crafted)
                    text += "\nCraft it: the market price is far above the reward.";
                text += $"\nYou carry {r.Have}";
            }
            if (p.Gross is { } g && p.Net is { } n)
                text += $"\nPayroll gil {Fmt.N(g)}, net {Fmt.N(n)}" + (r.Times > 1 ? " per allowance" : "");
        }
        text += "\n\nRight-click: skip until the next allowances";
        ImGui.SetTooltip(text);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            plugin.ToggleSkip(l.Id);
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
