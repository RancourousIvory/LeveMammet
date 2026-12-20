using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LeveMammet;

/// <summary>One leve's priced row (Scorer; same short names as leve-plan's old plan.json).</summary>
public sealed class PlanRow
{
    [JsonPropertyName("id")] public uint Id { get; set; }
    [JsonPropertyName("n")] public string Name { get; set; } = "";
    [JsonPropertyName("gil")] public int Gil { get; set; }

    /// <summary>Allowances one take costs (10 for (L) leves).</summary>
    [JsonPropertyName("cost")] public int Cost { get; set; } = 1;

    /// <summary>Turn-ins one allowance allows (1 + repeats).</summary>
    [JsonPropertyName("t")] public int TurnIns { get; set; } = 1;

    /// <summary>Turn-in item name and id, quantity per turn-in.</summary>
    [JsonPropertyName("it")] public string Item { get; set; } = "";
    [JsonPropertyName("iid")] public uint? ItemId { get; set; }
    [JsonPropertyName("q")] public int Qty { get; set; }

    /// <summary>"HQ", "NQ" or "-" (no item to buy).</summary>
    [JsonPropertyName("m")] public string Mode { get; set; } = "-";

    /// <summary>Market unit cost for the chosen quality, at the price snapshot.</summary>
    [JsonPropertyName("u")] public int? UnitCost { get; set; }

    /// <summary>World of the cheapest listing on the data center (null for older plans or nothing listed).</summary>
    [JsonPropertyName("w")] public string? BuyWorld { get; set; }

    /// <summary>Unit cost on your home world only (meta "home"); null when nothing is listed or sold there.</summary>
    [JsonPropertyName("uh")] public int? HomeUnitCost { get; set; }
    [JsonPropertyName("net")] public int? Net { get; set; }
    [JsonPropertyName("gross")] public int? Gross { get; set; }
    [JsonPropertyName("npa")] public int? NetPerAllowance { get; set; }
    [JsonPropertyName("gpa")] public int? GrossPerAllowance { get; set; }

    /// <summary>NPC vendor price (NQ), when a vendor sells the turn-in item; null otherwise.</summary>
    [JsonPropertyName("vp")] public int? VendorPrice { get; set; }

    /// <summary>"vendor" when the plan buys the item from an NPC vendor (cheaper than the market), "craft" when
    /// crafting it is cheaper than buying it, else "market".</summary>
    [JsonPropertyName("src")] public string? Source { get; set; }

    public bool FromVendor => Source == "vendor";
    public bool Crafted => Source == "craft";

    /// <summary>Cheapest price per item to buy it (market or vendor), whether or not the plan buys it.</summary>
    [JsonPropertyName("bu")] public int? BuyUnitCost { get; set; }

    /// <summary>What crafting one costs in bought ingredients (held ones free); null when you can't craft it.</summary>
    [JsonPropertyName("cu")] public int? CraftUnitCost { get; set; }

    /// <summary>Held ingredients (items) the craft uses, for the turn-ins planned.</summary>
    [JsonPropertyName("hu")] public int? HeldUsed { get; set; }

    /// <summary>Who gives the leve, and where (FFXIVCollect).</summary>
    [JsonPropertyName("who")] public string Who { get; set; } = "";
    [JsonPropertyName("loc")] public string Location { get; set; } = "";

    /// <summary>"Tradecraft", "Fieldcraft" or "Battlecraft".</summary>
    [JsonPropertyName("k")] public string Kind { get; set; } = "";

    /// <summary>When the plugin last asked Universalis for this item (Unix seconds); null when never.</summary>
    [JsonPropertyName("f")] public long? Fetched { get; set; }

    /// <summary>When a player last uploaded the item's market data to Universalis, on the data center and on
    /// the home world (Unix seconds). A fresh fetch of a market nobody has looked at is still an old price.</summary>
    [JsonPropertyName("up")] public long? Uploaded { get; set; }
    [JsonPropertyName("uph")] public long? UploadedHome { get; set; }

    /// <summary>Market sales per day.</summary>
    [JsonPropertyName("v")] public double? Velocity { get; set; }

    /// <summary>"Craft it": crafting is cheaper than buying (with no ingredient prices: the market price is far above the reward).</summary>
    [JsonPropertyName("craft")] public bool CraftIt { get; set; }

    /// <summary>Extra (repeat) turn-ins to do on this allowance: the ones that pay, or what the repeat setting asks for.</summary>
    [JsonPropertyName("xt")] public int ExtraTurnIns { get; set; }

    public bool Hq => Mode == "HQ";
    public bool HasItem => ItemId is > 0 && Qty > 0;

    /// <summary>Items needed for one allowance of this leve, including the repeats.</summary>
    public int ItemsNeeded => HasItem ? Qty * (1 + ExtraTurnIns) : 0;
}

public sealed class PlanMeta
{
    [JsonPropertyName("dc")] public string DataCenter { get; set; } = "";

    /// <summary>Home world whose prices are in <see cref="PlanRow.HomeUnitCost"/>, or "" when not fetched.</summary>
    [JsonPropertyName("home")] public string Home { get; set; } = "";
    /// <summary>Oldest per-item price fetch (so the date never flatters the data), and the newest.</summary>
    [JsonPropertyName("prices")] public DateTimeOffset? PricesAt { get; set; }
    [JsonPropertyName("pricesNewest")] public DateTimeOffset? PricesNewest { get; set; }
    [JsonPropertyName("built")] public DateTimeOffset? BuiltAt { get; set; }
}

public sealed class PlanDoc
{
    [JsonPropertyName("schema")] public int Schema { get; set; }
    [JsonPropertyName("rows")] public List<PlanRow> Rows { get; set; } = new();

    /// <summary>Best leves to repeat for gil, best first.</summary>
    [JsonPropertyName("spam")] public List<uint> Spam { get; set; } = new();

    /// <summary>The gil list's rows with repeats chosen by gil, when <see cref="Rows"/> has them chosen for XP or credit.</summary>
    [JsonIgnore] public Dictionary<uint, PlanRow> GilRows { get; set; } = new();
    [JsonPropertyName("meta")] public PlanMeta Meta { get; set; } = new();
}

/// <summary>
/// Every leve's gil, turn-in prices and the gil list. The plugin builds it itself (<see cref="Scorer"/>); the harness
/// can also load leve-plan's old plan.json from a file to compare.
/// </summary>
public sealed class PlanFile
{
    public const int SupportedSchema = 1;

    public string Path { get; private set; } = "";
    public PlanDoc? Doc { get; private set; }
    public Dictionary<uint, PlanRow> ById { get; private set; } = new();

    /// <summary>Why the plan isn't loaded, or empty when it is.</summary>
    public string Problem { get; private set; } = "Not loaded yet.";

    private DateTime loadedWrite;
    private DateTime lastCheck;

    public PlanRow? this[uint leveId] => ById.GetValueOrDefault(leveId);

    /// <summary>A leve's row when it's repeated for gil (phase 6).</summary>
    public PlanRow? ForGil(uint leveId) => Doc?.GilRows.GetValueOrDefault(leveId) ?? this[leveId];

    /// <summary>Uses a plan built in memory (the plugin's own Scorer).</summary>
    public void Set(PlanDoc doc)
    {
        Doc = doc;
        ById = doc.Rows.ToDictionary(r => r.Id);
        Problem = "";
    }

    /// <summary>Loads the file if the path changed or the file was rewritten. Checks at most every few seconds.</summary>
    public bool Refresh(string path, DateTime nowUtc, bool force = false)
    {
        if (!force && path == Path && (nowUtc - lastCheck).TotalSeconds < 5)
            return false;
        lastCheck = nowUtc;

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            var changed = Doc != null || path != Path;
            Clear(path, string.IsNullOrWhiteSpace(path) ? "No plan file path set." : $"{path} not found.");
            return changed;
        }

        var write = File.GetLastWriteTimeUtc(path);
        if (!force && path == Path && write == loadedWrite && Doc != null)
            return false;

        try
        {
            var doc = JsonSerializer.Deserialize<PlanDoc>(File.ReadAllText(path));
            if (doc == null || doc.Rows.Count == 0)
                throw new InvalidDataException("no rows");
            if (doc.Schema > SupportedSchema)
                throw new InvalidDataException($"schema {doc.Schema} is newer than this plugin understands ({SupportedSchema})");
            Doc = doc;
            ById = doc.Rows.ToDictionary(r => r.Id);
            Path = path;
            loadedWrite = write;
            Problem = "";
        }
        catch (Exception e)
        {
            Clear(path, $"Couldn't read {path}: {e.Message}");
        }
        return true;
    }

    private void Clear(string path, string problem)
    {
        Doc = null;
        ById = new();
        Path = path;
        loadedWrite = default;
        Problem = problem;
    }
}
