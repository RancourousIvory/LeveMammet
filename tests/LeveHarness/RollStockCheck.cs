using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using LeveMammet;

/// <summary>
/// What orchestrion rolls take is set aside from leves (--rolls): the inks themselves, the materials for the missing
/// ones, and what that does to a crafted leve's buy list and to ink leves that look ready to hand in. Holdings are made up.
/// </summary>
static class RollStockCheck
{
    public static int Run(LeveData data, RecipeData recipes, Dictionary<uint, int> vendors, string planData)
    {
        var bad = 0;
        void Expect(bool ok, string what)
        {
            Console.WriteLine($"{(ok ? "OK " : "BAD")} {what}");
            if (!ok) bad++;
        }
        uint Id(string name) => recipes.ByItem.Keys.Concat(recipes.ByItem.Values.SelectMany(l => l).SelectMany(r => r.Ingredients).Select(i => i.Item))
            .Distinct().First(i => recipes.Name(i) == name);
        string Show(IReadOnlyDictionary<uint, int> d) => d.Count == 0 ? "nothing" : string.Join(", ", d.Select(kv => $"{kv.Value} {recipes.Name(kv.Key)}"));
        RollStock Build(Dictionary<uint, int> wanted, Dictionary<uint, int> held) =>
            RollStock.Build(recipes, wanted, i => held.GetValueOrDefault(i), vendors.ContainsKey, _ => 100);
        bool Is(IReadOnlyDictionary<uint, int> d, params (uint, int)[] want) => RollStock.Same(d, want.ToDictionary(w => w.Item1, w => w.Item2));

        uint mythrilInk = Id("Enchanted Mythril Ink"), sand = Id("Mythril Sand"), scalekin = Id("Scalekin Blood"),
            goldInk = Id("Enchanted Gold Ink"), roseInk = Id("Enchanted Rose Gold Ink"), goldSand = Id("Gold Sand"),
            spoken = Id("Spoken Blood"), minium = Id("Minium"), aurumInk = Id("Enchanted Aurum Regis Ink");

        var a = Build(new() { [mythrilInk] = 1 }, new() { [sand] = 3 });
        Expect(Is(a.Needed, (mythrilInk, 1), (sand, 2), (scalekin, 1)) && Is(a.SetAside, (sand, 2)) && a.Free(sand, 3) == 1,
            $"a missing ink sets its materials aside: needs {Show(a.Needed)}; aside {Show(a.SetAside)}");
        var b = Build(new() { [mythrilInk] = 1 }, new() { [mythrilInk] = 2, [sand] = 3 });
        Expect(Is(b.Needed, (mythrilInk, 1)) && Is(b.SetAside, (mythrilInk, 1)), $"an ink you hold is enough: aside {Show(b.SetAside)}");
        var c = Build(new() { [aurumInk] = 2 }, new() { [Id("Aurum Regis Sand")] = 50 });
        Expect(Is(c.Needed, (aurumInk, 2)) && c.SetAside.Count == 0, "a missing ink a vendor sells is bought, not crafted");
        var d = Build(new() { [goldInk] = 1, [roseInk] = 1 }, new() { [goldInk] = 1, [goldSand] = 99, [minium] = 4 });
        Expect(Is(d.Needed, (goldInk, 2), (roseInk, 1), (goldSand, 3), (spoken, 1), (minium, 9)) && Is(d.SetAside, (goldInk, 1), (goldSand, 3), (minium, 4)),
            $"one held Gold Ink isn't used twice: needs {Show(d.Needed)}; aside {Show(d.SetAside)}");
        Expect(Build(new(), new() { [sand] = 3 }).SameAs(RollStock.None), "no rolls: nothing set aside");

        // 2 NQ and 3 HQ in the bags, 1 more on a retainer.
        int Bag(uint i, bool hq) => i == sand ? (hq ? 3 : 2) : 0;
        string Free(int aside)
        {
            var f = new RollStock(new Dictionary<uint, int>(), new Dictionary<uint, int> { [sand] = aside }).FreeHere(Bag, _ => 6);
            return $"{f(sand, false)}+{f(sand, true)}";
        }
        var free = new[] { 1, 2, 4, 6 }.Select(Free).ToList();
        Expect(free.SequenceEqual(["2+3", "1+3", "0+2", "0+0"]), $"set aside 1, 2, 4, 6 of 6: NQ+HQ left in the bags {string.Join(", ", free)}");

        // A leve that turns in an ink: ready with the ink in the bags, not when it's set aside.
        var inkLeve = data.Leves.First(l => l.Kind == LeveKind.Trade && l.TurnInItem == mythrilInk);
        var you = new PlayerSnapshot { IsDone = _ => false, ClassLevel = _ => 100, CombatLevel = 100,
            ItemCount = (i, hq) => i == mythrilInk && !hq ? inkLeve.TurnInQty : 0 };
        var saved = Build(new() { [mythrilInk] = inkLeve.TurnInQty }, new() { [mythrilInk] = inkLeve.TurnInQty });
        int ReadyFor(PlayerSnapshot p) => TurnIns.Ready(data, p, [], new HashSet<uint>()).Count(t => t.Leve.TurnInItem == mythrilInk);
        var keeping = you.WithItems(saved.FreeHere(you.ItemCount, _ => inkLeve.TurnInQty));
        Expect(ReadyFor(you) == 1 && ReadyFor(keeping) == 0, $"\"{inkLeve.Name}\": ready with {inkLeve.TurnInQty} ink in the bags, not when a roll needs it");

        // Crafting that leve's inks with just enough sand held: all free before, bought or crafted once some is set aside.
        // Scored against the frozen prices.
        var store = MarketStore.Load(planData);
        foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, MarketItem>>(File.ReadAllText(Path.Combine(planData, "ingredients.json")))!)
            store.Dc.TryAdd(k, v);
        var recipe = recipes.Pick(mythrilInk, inkLeve.ClassJobId)!;
        var held = new Dictionary<uint, int> { [sand] = 2 * inkLeve.TurnInQty };
        var aside = Build(new() { [mythrilInk] = 1 }, held);
        (int Held, int Other) Sand(IReadOnlyDictionary<uint, int> stock)
        {
            var steps = new List<CraftStep>();
            new CraftCoster(recipes, store, vendors, _ => 100, stock).Craft(recipe, inkLeve.TurnInQty, new(), steps);
            return (steps.Where(s => s.Item == sand && s.How == "held").Sum(s => s.Qty), steps.Where(s => s.Item == sand && s.How != "held").Sum(s => s.Qty));
        }
        var before = Sand(held);
        var after = Sand(held.ToDictionary(kv => kv.Key, kv => aside.Free(kv.Key, kv.Value)));
        Expect(before == (held[sand], 0) && after == (held[sand] - 2, 2),
            $"crafting {inkLeve.TurnInQty} for the leve uses {before.Held} held sand; with 2 set aside {after.Held} held and {after.Other} to get");
        Console.WriteLine(bad == 0 ? "All good." : $"{bad} bad");
        return bad == 0 ? 0 : 1;
    }
}
