using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace LeveMammet;

/// <summary>One market-board listing or sale, as Universalis returns it.</summary>
public sealed class MarketEntry
{
    [JsonPropertyName("pricePerUnit")] public int PricePerUnit { get; set; }
    [JsonPropertyName("hq")] public bool Hq { get; set; }
    [JsonPropertyName("quantity")] public int Quantity { get; set; }
    [JsonPropertyName("worldName")] public string? WorldName { get; set; }
}

/// <summary>One item's market on a data center or world (Universalis's fields, same names).</summary>
public sealed class MarketItem
{
    [JsonPropertyName("minPriceNQ")] public int MinPriceNq { get; set; }
    [JsonPropertyName("minPriceHQ")] public int MinPriceHq { get; set; }
    [JsonPropertyName("listings")] public List<MarketEntry> Listings { get; set; } = new();
    [JsonPropertyName("recentHistory")] public List<MarketEntry> RecentHistory { get; set; } = new();
    [JsonPropertyName("hqSaleVelocity")] public double HqSaleVelocity { get; set; }
    [JsonPropertyName("nqSaleVelocity")] public double NqSaleVelocity { get; set; }

    /// <summary>When a player last uploaded this market to Universalis (Unix milliseconds).</summary>
    [JsonPropertyName("lastUploadTime")] public long LastUploadTime { get; set; }
}

/// <summary>
/// Market data for the turn-in items on the data center ("dc") and the home world ("home"), with when each item
/// was last fetched. Saved as prices.json, prices_home.json and price_fetched.json (the files leve-plan's retired update.py
/// used, so the two can be compared on the same data).
/// </summary>
public sealed class MarketStore
{
    public Dictionary<string, MarketItem> Dc { get; private set; } = new();
    public Dictionary<string, MarketItem> Home { get; private set; } = new();

    /// <summary>market ("dc" or "home") → item id → last fetch (Unix seconds).</summary>
    public Dictionary<string, Dictionary<string, double>> Fetched { get; private set; } = new() { ["dc"] = new(), ["home"] = new() };

    /// <summary>The data center and world these prices are for, or null when not known (nothing fetched yet).</summary>
    public string? DcName { get; private set; }
    public string? HomeName { get; private set; }

    /// <summary>
    /// Drops prices that belong to another data center or world, so they're never shown under the new name. True when
    /// something changed. Call it holding the lock.
    /// </summary>
    public bool SetSource(string dc, string home)
    {
        var changed = false;
        if (DcName != dc)
        {
            Dc.Clear();
            Fetched["dc"].Clear();
            DcName = dc;
            changed = true;
        }
        if (HomeName != home)
        {
            Home.Clear();
            Fetched["home"].Clear();
            HomeName = home;
            changed = true;
        }
        return changed;
    }

    public string Dir { get; }

    public MarketStore(string dir)
    {
        Dir = dir;
    }

    public static MarketStore Load(string dir)
    {
        var s = new MarketStore(dir);
        s.Dc = Read<Dictionary<string, MarketItem>>(Path.Combine(dir, "prices.json")) ?? new();
        s.Home = Read<Dictionary<string, MarketItem>>(Path.Combine(dir, "prices_home.json")) ?? new();
        var f = Read<Dictionary<string, Dictionary<string, double>>>(Path.Combine(dir, "price_fetched.json"));
        if (f != null)
            s.Fetched = f;
        var source = Read<Dictionary<string, string>>(Path.Combine(dir, "price_source.json"));
        s.DcName = source?.GetValueOrDefault("dc");
        s.HomeName = source?.GetValueOrDefault("home");
        s.Fetched.TryAdd("dc", new());
        s.Fetched.TryAdd("home", new());
        return s;
    }

    /// <summary>
    /// A copy that later fetches don't touch (they replace MarketItems, never change one), so scoring and saving can
    /// run without holding the store's lock. Call it holding the lock.
    /// </summary>
    public MarketStore Snapshot() => new(Dir)
    {
        Dc = new Dictionary<string, MarketItem>(Dc),
        Home = new Dictionary<string, MarketItem>(Home),
        DcName = DcName,
        HomeName = HomeName,
        Fetched = Fetched.ToDictionary(kv => kv.Key, kv => new Dictionary<string, double>(kv.Value)),
    };

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        // The source goes last and is gone while the others are written: a crash in between means "unknown", which is
        // fetched again, never one world's prices under another's name.
        var source = Path.Combine(Dir, "price_source.json");
        File.Delete(source);
        Write(Path.Combine(Dir, "prices.json"), Dc);
        Write(Path.Combine(Dir, "prices_home.json"), Home);
        Write(Path.Combine(Dir, "price_fetched.json"), Fetched);
        Write(source, new Dictionary<string, string> { ["dc"] = DcName ?? "", ["home"] = HomeName ?? "" });
    }

    public void AppendLog(object entry)
    {
        Directory.CreateDirectory(Dir);
        var log = Path.Combine(Dir, "refresh_log.jsonl");
        if (File.Exists(log) && new FileInfo(log).Length > 1_000_000)
            File.Move(log, log + ".old", true);
        File.AppendAllText(log, JsonSerializer.Serialize(entry) + "\n");
    }

    private static T? Read<T>(string file) where T : class
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file)) : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;  // fetched again
        }
    }

    /// <summary>
    /// Through a temp file, so a crash never leaves half a file. Streamed: prices.json is over 1 MB, and building it as
    /// one string lands on the large object heap, whose collection pauses the game's thread too.
    /// </summary>
    private static void Write(string file, object value)
    {
        using (var fs = File.Create(file + ".tmp"))
            JsonSerializer.Serialize(fs, value);
        File.Move(file + ".tmp", file, true);
    }
}

public sealed class RateLimitedException(string message) : Exception(message);

/// <summary>
/// Universalis market API. Its published limits: 25 requests a second, 8 connections per IP, 100 item ids per
/// request. This asks one request at a time, at most 4 a second, and honours 429 Retry-After (up to 2 minutes;
/// longer stops the run).
/// </summary>
public sealed class Universalis
{
    private const string Fields = "items.minPriceNQ,items.minPriceHQ,items.listings.pricePerUnit,items.listings.hq,items.listings.quantity," +
                                  "items.listings.worldName,items.hqSaleVelocity,items.nqSaleVelocity,items.lastUploadTime," +
                                  "items.recentHistory.pricePerUnit,items.recentHistory.hq,unresolvedItems";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    static Universalis() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("LeveMammet/1.0");

    public int Requests { get; private set; }
    public int Http429 { get; private set; }
    public List<string> Errors { get; } = new();

    /// <summary>The latest fetch stopped early because a request kept failing.</summary>
    public bool GaveUp { get; private set; }

    /// <summary>Ids Universalis said it has no market for (unmarketable items), over every fetch.</summary>
    public HashSet<string> Unresolved { get; } = new();

    /// <summary>
    /// Fetches <paramref name="items"/> on a data center or world. Returns the items that came back and the ids
    /// asked in requests that succeeded (counted as fetched even if Universalis had no data for them). Stops at the
    /// first request that fails for good (<see cref="GaveUp"/>): the rest would only hammer a service that's down.
    /// </summary>
    public (Dictionary<string, MarketItem> Items, HashSet<string> Asked) Fetch(string where, IReadOnlyList<uint> items, CancellationToken ct)
    {
        var got = new Dictionary<string, MarketItem>();
        var asked = new HashSet<string>();
        GaveUp = false;
        for (var i = 0; i < items.Count; i += 100)
        {
            var chunk = items.Skip(i).Take(100).ToList();
            var ids = string.Join(",", chunk);
            if (chunk.Count == 1)
                ids += "," + ids;  // a single id returns the item itself, not {"items": {...}}
            using var doc = Get($"https://universalis.app/api/v2/{Uri.EscapeDataString(where)}/{ids}?listings=10&entries=10&fields={Fields}", chunk.Count == 1, chunk[0], ct);
            if (doc == null)
            {
                GaveUp = true;
                break;
            }
            else
            {
                asked.UnionWith(chunk.Select(c => c.ToString()));
                if (doc.RootElement.TryGetProperty("unresolvedItems", out var none) && none.ValueKind == JsonValueKind.Array)
                    Unresolved.UnionWith(none.EnumerateArray().Select(e => e.ToString()));
                if (doc.RootElement.TryGetProperty("items", out var its))
                    foreach (var p in its.EnumerateObject())
                        got[p.Name] = p.Value.Deserialize<MarketItem>()!;
            }
            Wait(250, ct);
        }
        return (got, asked);
    }

    /// <summary>Sleeps, but wakes and throws as soon as the plugin unloads (Thread.Sleep would hold it up to 2 minutes).</summary>
    private static void Wait(int ms, CancellationToken ct)
    {
        ct.WaitHandle.WaitOne(ms);
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>Parsed from the response stream (pooled buffers), not a string: a 100-item reply is several hundred KB.</summary>
    private JsonDocument? Get(string url, bool single, uint id, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                Requests++;
                using var r = Http.GetAsync(url, ct).GetAwaiter().GetResult();
                if (r.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    Http429++;
                    var wait = (int)(r.Headers.RetryAfter?.Delta?.TotalSeconds ?? 30);
                    if (wait > 120)
                        throw new RateLimitedException($"429 with Retry-After {wait}s");
                    Wait(wait * 1000, ct);
                    continue;
                }
                if (r.IsSuccessStatusCode)
                {
                    using var body = r.Content.ReadAsStream(ct);
                    return JsonDocument.Parse(body);
                }
                Errors.Add($"HTTP {(int)r.StatusCode}");
                // One item asked alone that has no market is a 404, not {"unresolvedItems": [...]}.
                if (r.StatusCode == HttpStatusCode.NotFound && single)
                    return JsonDocument.Parse($"{{\"unresolvedItems\":[{id}]}}");
                if ((int)r.StatusCode is >= 400 and < 500 and not 408)
                    return null;  // asking again won't change the answer
            }
            catch (RateLimitedException)
            {
                throw;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                Errors.Add($"{e.GetType().Name}: {e.Message}"[..Math.Min(120, e.GetType().Name.Length + 2 + e.Message.Length)]);
            }
            Wait((3 + attempt * 4) * 1000, ct);
        }
        return null;
    }
}
