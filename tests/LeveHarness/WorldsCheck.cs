using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using LeveMammet;
using Lumina;

/// <summary>Live: the Settings data center list against Universalis's own (its Chinese, Korean and Taiwanese ones aside).</summary>
static class WorldsCheck
{
    public static int Run(GameData gd)
    {
        var mine = Worlds.Build(gd.Excel);
        using var http = new HttpClient();
        JsonElement Get(string what) => JsonDocument.Parse(http.GetStringAsync("https://universalis.app/api/v2/" + what).GetAwaiter().GetResult()).RootElement;
        var names = Get("worlds").EnumerateArray().ToDictionary(w => w.GetProperty("id").GetInt32(), w => w.GetProperty("name").GetString()!);
        string[] regions = ["Japan", "North-America", "Europe", "Oceania"];
        var theirs = Get("data-centers").EnumerateArray().Where(d => regions.Contains(d.GetProperty("region").GetString()))
            .ToDictionary(d => d.GetProperty("name").GetString()!, d => d.GetProperty("worlds").EnumerateArray().Select(w => names[w.GetInt32()]).ToHashSet());
        var bad = 0;
        foreach (var dc in mine.Keys.Union(theirs.Keys).Order())
        {
            var ok = mine.TryGetValue(dc, out var m) && theirs.TryGetValue(dc, out var t) && t.SetEquals(m);
            if (!ok) bad++;
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {dc}: {string.Join(", ", m ?? new List<string>())}");
        }
        Console.WriteLine($"{mine.Count} data centers, {mine.Values.Sum(l => l.Count)} worlds, {bad} wrong");
        return bad == 0 && mine["Aether"].Contains("Siren") ? 0 : 1;
    }
}
