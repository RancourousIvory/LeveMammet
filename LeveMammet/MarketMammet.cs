using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LeveMammet;

/// <summary>
/// Keeps market prices fresh by itself: an item is re-fetched from Universalis when its last fetch is older than
/// <see cref="Configuration.PriceMaxAgeDays"/>, or <see cref="Configuration.PriceHotHours"/> for items in today's
/// leves, the buy list and the gil list. In the background, never in combat, a duty or a zone change, one run at a time; after a
/// failure it waits 15 minutes, doubling up to 6 hours. Every run is logged to refresh_log.jsonl in the plugin's
/// config folder.
/// </summary>
public sealed class MarketMammet : IDisposable
{
    private readonly CancellationTokenSource cts = new();
    private Task? running;
    private DateTime nextCheck = DateTime.MinValue;
    private DateTime notBefore = DateTime.MinValue;
    private int failures;
    private bool loggedWait;

    public MarketStore Store { get; }
    public PriceAge? Age { get; private set; }
    public bool Running => running is { IsCompleted: false };
    public DateTime? LastRunAt { get; private set; }
    public string LastResult { get; private set; } = "";
    public bool LastFailed { get; private set; }

    /// <summary>Why no refresh starts now when one is due (combat, back-off, ...); "" otherwise.</summary>
    public string Waiting { get; private set; } = "";

    /// <summary>Set when a run stored new prices, so the plugin re-scores.</summary>
    public volatile bool Changed;

    public MarketMammet(string dir)
    {
        Store = MarketStore.Load(dir);
    }

    /// <param name="items">Every priced item (tradecraft turn-ins), on the data center and the home world.</param>
    /// <param name="dcOnly">Priced on the data center only: crafting ingredients.</param>
    /// <param name="force">Refresh now: every item counts as stale and back-off is ignored.</param>
    /// <param name="hotItems">Items with the shorter age limit; only asked for when a check is due, not on every call.</param>
    /// <param name="gameBusy">The game condition that holds a refresh back (combat, a duty ...), or "".</param>
    public void Tick(Configuration config, PlanFile plan, IReadOnlyCollection<uint> items, IReadOnlyCollection<uint> dcOnly,
        Func<IReadOnlySet<uint>> hotItems, Func<string> gameBusy, DateTime now, bool force = false)
    {
        bool moved;
        lock (Store)
            moved = Store.SetSource(config.DataCenter, config.HomeWorld);
        if (moved)
        {
            // Another data center or world: the old prices are gone, so fetch again without waiting out a back-off.
            Changed = true;
            nextCheck = notBefore = DateTime.MinValue;
            failures = 0;
        }
        if (!force && now < nextCheck)
            return;
        nextCheck = now.AddSeconds(30);
        var hot = hotItems();
        if (plan.Doc != null)
            Age = PriceAge.Check(plan.Doc.Rows, hot, DateTimeOffset.UtcNow, config.PriceMaxAgeDays, config.PriceHotHours);
        Waiting = "";
        if (Running)
            nextCheck = now.AddSeconds(2);  // look again soon after it ends: the settings may have moved meanwhile
        if (Running || (!config.AutoRefreshPrices && !force))
            return;
        var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        var maxDays = force ? 0 : config.PriceMaxAgeDays;
        var hotHours = force ? 0 : config.PriceHotHours;
        var dc = PriceAge.StaleItems(Store.Fetched["dc"], items.Concat(dcOnly).Distinct(), hot, nowUnix, maxDays, hotHours);
        var home = string.IsNullOrWhiteSpace(config.HomeWorld) ? new List<uint>() : PriceAge.StaleItems(Store.Fetched["home"], items, hot, nowUnix, maxDays, hotHours);
        if (dc.Count == 0 && home.Count == 0)
            return;
        if (!force && now < notBefore)
        {
            Waiting = $"next try {notBefore.ToLocalTime():HH:mm}";
            return;
        }
        if (!force && gameBusy() is { Length: > 0 } busy)
        {
            Waiting = $"waiting until you're out of combat or a duty ({busy})";
            if (!loggedWait)
                Plugin.Log.Information($"Leve Mammet prices: {dc.Count + home.Count} stale, waiting: {busy}");
            loggedWait = true;
            return;
        }
        loggedWait = false;
        Plugin.Log.Information($"Leve Mammet prices: fetching {dc.Count} on {config.DataCenter}, {home.Count} on {config.HomeWorld}");
        LastRunAt = now;
        var dataCenter = config.DataCenter;
        var homeWorld = config.HomeWorld;
        var oldestBefore = OldestHours(items, nowUnix);
        running = Task.Run(() => Run(dataCenter, homeWorld, dc, home, hot.Count, items, oldestBefore));
    }

    /// <summary>Hours since the oldest item was fetched, or null when some item was never fetched.</summary>
    private double? OldestHours(IReadOnlyCollection<uint> items, double nowUnix)
    {
        lock (Store)
        {
            if (items.Count == 0 || items.Any(i => !Store.Fetched["dc"].ContainsKey(i.ToString())))
                return null;
            return Math.Round(items.Max(i => nowUnix - Store.Fetched["dc"][i.ToString()]) / 3600, 1);
        }
    }

    private void Run(string dataCenter, string homeWorld, List<uint> dc, List<uint> home, int hot, IReadOnlyCollection<uint> items, double? oldestBefore)
    {
        var started = DateTime.UtcNow;
        var api = new Universalis();
        var entry = new Dictionary<string, object?>
        {
            ["at"] = started.ToString("yyyy-MM-ddTHH:mm:ssZ"), ["mode"] = "plugin", ["hot"] = hot, ["items"] = items.Count,
            ["oldestHoursBefore"] = oldestBefore, ["staleDc"] = dc.Count, ["staleHome"] = home.Count,
        };
        try
        {
            int fetchedDc = 0, fetchedHome = 0;
            if (dc.Count > 0)
                fetchedDc = Merge(api, dataCenter, dc, "dc");
            if (home.Count > 0)
                fetchedHome = Merge(api, homeWorld, home, "home");
            MarketStore copy;
            lock (Store)
                copy = Store.Snapshot();
            copy.Save();  // outside the lock: the game thread snapshots the store too
            entry["fetchedDc"] = fetchedDc;
            entry["fetchedHome"] = fetchedHome;
            entry["status"] = "ok";
            failures = 0;
            LastFailed = false;
            LastResult = $"{fetchedDc + fetchedHome} prices fetched";
            // Not when the settings moved during the run: the new world's prices are still missing.
            lock (Store)
                if (Store.DcName == dataCenter && Store.HomeName == homeWorld)
                    notBefore = DateTime.UtcNow.AddMinutes(30);
            Changed = true;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e)
        {
            // Any failure backs off. An exception that escaped here used to end the task with no back-off set, so the
            // next Tick (30 s later) started the same full refresh again, indefinitely.
            if (e is not (RateLimitedException or InvalidOperationException or System.IO.IOException))
                Plugin.Log.Error(e, "Leve Mammet prices: refresh failed");
            failures++;
            LastFailed = true;
            LastResult = e.Message;
            entry["status"] = "failed";
            entry["error"] = e.Message;
            notBefore = DateTime.UtcNow.AddMinutes(Math.Min(15 * Math.Pow(2, failures - 1), 6 * 60));
            Changed = Store.Dc.Count > 0;  // whatever was merged before the failure still counts
        }
        entry["oldestHoursAfter"] = OldestHours(items, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
        entry["seconds"] = Math.Round((DateTime.UtcNow - started).TotalSeconds, 1);
        entry["requests"] = api.Requests;
        entry["http429"] = api.Http429;
        entry["errors"] = api.Errors.Take(10).ToList();
        try
        {
            Store.AppendLog(entry);
        }
        catch (System.IO.IOException)
        {
        }
        Plugin.Log.Information($"Leve Mammet prices: {LastResult} ({entry["seconds"]}s, {api.Requests} requests, {api.Http429} 429s)");
    }

    private int Merge(Universalis api, string where, List<uint> items, string market)
    {
        var (got, asked) = api.Fetch(where, items, cts.Token);
        lock (Store)
        {
            if ((market == "dc" ? Store.DcName : Store.HomeName) != where)
                return 0;  // the setting changed meanwhile; these prices are for the old one
            var into = market == "dc" ? Store.Dc : Store.Home;
            foreach (var (k, v) in got)
                into[k] = v;
            var t = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            foreach (var k in asked)
                if (got.ContainsKey(k) || api.Unresolved.Contains(k))
                    Store.Fetched[market][k] = t;
        }
        var answered = asked.Count(k => got.ContainsKey(k) || api.Unresolved.Contains(k));
        if (api.GaveUp)
            throw new InvalidOperationException($"{where}: Universalis isn't answering ({api.Errors.LastOrDefault() ?? "rate limited"}); got {answered} of {items.Count} items");
        if (answered < items.Count * 0.8)
            throw new InvalidOperationException($"{where}: only {answered} of {items.Count} items came back (Universalis may be busy)");
        return got.Count;
    }

    /// <summary>Stops a running refresh: every wait in it watches this token, so it ends within moments.</summary>
    public void Dispose() => cts.Cancel();
}
