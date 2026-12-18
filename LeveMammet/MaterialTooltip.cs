using System;
using System.Linq;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace LeveMammet;

/// <summary>
/// Adds a line to the item tooltip of anything in a tradecraft leve's recipe tree: which unfinished leves still use
/// it and how many, or that none do any more. Works like Faded Copy Check's tooltip: the string array and fields
/// ItemDetail uses move between game versions, so the first time a leve material is hovered every string array is
/// searched for that item's name and description; the place found is remembered in the configuration.
/// </summary>
public sealed unsafe class MaterialTooltip : IDisposable
{
    public const string Marker = "Leve material:";

    private readonly Plugin plugin;
    private readonly ExcelSheet<Item> items;
    private bool warnedNotFound;
    private DateTime nextSearch = DateTime.MinValue;

    public int ArrayIndex { get; private set; } = -1;
    public int NameField { get; private set; } = -1;
    public int DescriptionField { get; private set; } = -1;
    public string LastIssue { get; private set; } = "Hover a crafting material to set up the tooltip.";

    public MaterialTooltip(Plugin plugin)
    {
        this.plugin = plugin;
        items = Plugin.DataManager.GetExcelSheet<Item>();
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PreRequestedUpdate, "ItemDetail", OnRequestedUpdate);
    }

    public void Dispose() =>
        Plugin.AddonLifecycle.UnregisterListener(AddonEvent.PreRequestedUpdate, "ItemDetail", OnRequestedUpdate);

    private void OnRequestedUpdate(AddonEvent type, AddonArgs args)
    {
        try
        {
            if (!plugin.Config.MaterialTooltip || plugin.Materials is not { } idx)
                return;
            if (args is not AddonRequestedUpdateArgs update || update.StringArrayData == 0)
                return;
            var item = (uint)(Plugin.GameGui.HoveredItem % 500_000); // strip HQ (+1,000,000) and collectable (+500,000)
            if (item == 0 || !idx.Knows(item) || !items.TryGetRow(item, out var row))
                return;
            var name = row.Name.ExtractText();
            var arrays = (StringArrayData**)update.StringArrayData;
            var count = ArrayCount();
            if (ArrayIndex < 0)
            {
                if (DateTime.UtcNow < nextSearch)
                    return;
                Locate(arrays, count, name, row.Description.ExtractText());
                if (ArrayIndex < 0)
                    return;
            }
            var strings = ArrayIndex < count ? arrays[ArrayIndex] : null;
            if (strings == null || strings->Size <= Math.Max(NameField, DescriptionField))
                return;
            // The tooltip's own name field decides which item this is; HoveredItem can lag behind.
            if (!(Read(strings, NameField)?.TextValue ?? "").Contains(name, StringComparison.Ordinal))
                return;
            // Unreadable (Dalamud can't parse it): leave the game's text alone rather than replace it with ours, as
            // Faded Copy Check does since its 2026-12-09 fix. An empty description is fine: many materials have none.
            if (Read(strings, DescriptionField) is not { } description)
                return;
            if (description.TextValue.Contains(Marker, StringComparison.Ordinal))
                return; // already added on an earlier pass
            var text = plugin.MaterialLine(item);
            if (text.Length == 0)
                return;
            var builder = new SeStringBuilder();
            if (description.Payloads.Count > 0)
                builder.Append(description).Append("\n\n");
            builder.AddUiForeground(idx.StillNeeded(item) ? (ushort)45 : (ushort)4).AddText(text).AddUiForegroundOff();
            strings->SetValue(DescriptionField, builder.Build().EncodeWithNullTerminator(), false, true, false);
        }
        catch (Exception e)
        {
            LastIssue = $"Error: {e.Message}";
            Plugin.Log.Error(e, "Leve Mammet: could not add the material tooltip line");
        }
    }

    private static int ArrayCount()
    {
        var module = RaptureAtkModule.Instance();
        return module == null ? 0 : module->AtkArrayDataHolder.StringArrayCount;
    }

    private void Locate(StringArrayData** arrays, int count, string name, string description)
    {
        // Items with no description can't show where the description field is; wait for one that has one.
        var descStart = description.Length > 24 ? description[..24] : description;
        if (descStart.Length < 8)
            return;
        var remembered = plugin.Config.TooltipArray;
        var order = Enumerable.Range(0, count).OrderBy(a => a == remembered ? 0 : 1);
        foreach (var a in order)
        {
            var arr = arrays[a];
            if (arr == null || arr->Size < 2 || arr->Size > 400)
                continue;
            int nameField = -1, descField = -1;
            for (var f = 0; f < arr->Size; f++)
            {
                var text = Read(arr, f)?.TextValue ?? "";
                if (text.Length == 0)
                    continue;
                if (nameField < 0 && text.Contains(name, StringComparison.Ordinal))
                    nameField = f;
                else if (descField < 0 && text.Contains(descStart, StringComparison.Ordinal))
                    descField = f;
            }
            if (nameField >= 0 && descField >= 0)
            {
                (ArrayIndex, NameField, DescriptionField) = (a, nameField, descField);
                LastIssue = "";
                if (plugin.Config.TooltipArray != a)
                {
                    plugin.Config.TooltipArray = a;
                    plugin.Config.Save();
                }
                Plugin.Log.Information($"Leve Mammet: ItemDetail text is in string array {a} (name field {nameField}, description field {descField})");
                return;
            }
        }
        nextSearch = DateTime.UtcNow.AddSeconds(30);  // the search reads every string array: not on every hover
        LastIssue = $"Couldn't find the tooltip text for {name} in {count} string arrays.";
        if (!warnedNotFound)
        {
            warnedNotFound = true;
            Plugin.Log.Warning($"Leve Mammet: {LastIssue}");
        }
    }

    /// <summary>The field's text: empty when unset, null when Dalamud's parser can't read it (some arrays hold such strings).</summary>
    private static SeString? Read(StringArrayData* arr, int field)
    {
        byte* p = arr->StringArray[field];
        if (p == null)
            return new SeString();
        try
        {
            return MemoryHelper.ReadSeStringNullTerminated((nint)p);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
