using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;

/// <summary>
/// --update-givers: rewrites LeveMammet/givers.json from FFXIVCollect's leve list (who gives each leve, where, and a
/// fieldcraft leve's turn-in item). Run after a patch adds leves, then rebuild the plugin.
/// </summary>
public static class GiversTool
{
    public static int Run(string outPath)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LeveMammet/1.0");
        var json = http.GetStringAsync("https://ffxivcollect.com/api/leves").GetAwaiter().GetResult();
        var rows = JsonDocument.Parse(json).RootElement.GetProperty("results").EnumerateArray().ToList();
        float F(JsonElement e) => float.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            foreach (var r in rows.OrderBy(r => r.GetProperty("id").GetUInt32()))
            {
                var loc = r.GetProperty("location");
                w.WriteStartArray(r.GetProperty("id").GetUInt32().ToString());
                w.WriteStringValue(r.GetProperty("issuer").GetString());
                w.WriteStringValue(loc.GetProperty("name").GetString());
                w.WriteNumberValue(F(loc.GetProperty("x")));
                w.WriteNumberValue(F(loc.GetProperty("y")));
                if (r.GetProperty("craft").GetString() == "Fieldcraft" && r.TryGetProperty("item", out var it) && it.ValueKind == JsonValueKind.Object
                    && it.TryGetProperty("id", out var iid) && iid.ValueKind == JsonValueKind.Number)
                {
                    w.WriteNumberValue(iid.GetUInt32());
                    w.WriteNumberValue(it.GetProperty("quantity").GetInt32());
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        File.WriteAllBytes(outPath, ms.ToArray());
        Console.WriteLine($"Wrote {rows.Count} leves to {outPath}");
        return 0;
    }
}
