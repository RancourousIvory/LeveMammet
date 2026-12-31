# Leve Mammet

> [!NOTE]
> **AI disclosure:** This plugin was created with the use of AI (Anthropic's Claude).

A Dalamud plugin (API 15) that runs a leve achievement plan in game: leve allowances, the time to the next three, which phase of the plan you're on, today's leves with gil, a buy list, and a material order, all worked out from the leves the game says you've finished.

**Self-contained.** The plugin prices every leve itself: market prices from Universalis, NPC vendor prices and rewards from the game files, and who gives each leve from a table it ships with.

Everything in game is read-only: it reads QuestManager, PlayerState and inventories, and never sends anything to the game server. Its only network use is Universalis's public market API. **Allagan Tools craft list** and the widget's **Make Artisan list** each add a list to that plugin through its own plugin calls, only when you click them. One optional feature, [off by default](#allagan-tools-retired-leve-materials), edits another plugin's config file.

## What's in this version

**Widget** (small borderless window, like Island Mammet's reminder):

- `Leves 14/100 · +3 in 4:12`. The count turns amber when the 100 cap is within a day (adjustable) and red at the cap.
- How many leves are in your journal; hover for their names.
- The current phase with a progress bar, e.g. `Phase 3 · Culinarian 41/125`, plus allowances left in the phase and how many leves you can take right now.
- Hover the phase line for its achievements and a hint; click it to open Leve Mammet. **×** hides the widget until the next allowances arrive.
- **Today's leves** (see below), grouped by levemete, with a flag button per levemete and a buy list. Both can be turned off in Settings.
- **Make Artisan list** makes a crafting list in Artisan of today's tradecraft turn-ins and their prerequisites, deepest first, with nothing to copy or import. Clicking again with nothing changed doesn't make a copy; if the plan has changed, you get another list with a number after the name. It needs a version of Artisan that lets other plugins add lists (5.0.5.0 does).
- `✓ 3 finished since the last allowances` once you start turning leves in.
- Hides in duties, combat and cutscenes (each configurable). Drag it where you want it, drag an edge or corner to resize it, then tick **Lock position and size**. Long lines wrap to the width you choose, and it scrolls when it is too short for everything.
- Server info bar: `Leves 14 · P3 41/125`. Click it to open Leve Mammet.

**`/leve` window:**

- **Today:** today's leves with gil per row (Payroll gil and net after buying), the batch total, and the leves you've skipped. Two buttons copy an Artisan crafting list of today's tradecraft turn-ins: **Artisan list: turn-in items**, or **Artisan list + prerequisites**, which also crafts the intermediates the plan crafts, deepest first. Ingredients cheaper to buy, or already held, are left out (they're on the buy list). Import it in Artisan with Crafting Lists → Import List From Clipboard (Artisan Export). A third button, [**Allagan Tools craft list**](#allagan-tools-todays-craft-list), sends the turn-in items to Allagan Tools.
- **Plan:** the six phases with allowances and days left at 6 a day, then the leves you can take now for the current phase, grouped by levemete (lowest level first for tradecraft, highest for the other phases). Click the flag to put the levemete on the map.
- **Checks:** the raw values the plugin reads (allowances, next tick in local and UTC, GC, class levels, done counts per class, journal). Use this to confirm the reads in game.
- **Settings:** widget options, cap warning, pinning a phase, allowances per session, and market prices (data center, home world, keep fresh, age limits, **Refresh all prices now**).

`/leve widget` turns the widget on or off.

### The phases

The current phase is the first one with a leve you can take now.

| # | Phase | Counted from |
|---|---|---|
| 1 | Uphill Battle IV | 150 − unique battlecraft leves done |
| 2 | Company leves | 15 per GC − done; only your current GC's leves are doable |
| 3 | Tradecraft | normal tradecraft leves not done; one crafter at a time, Culinarian and Alchemist first |
| 4 | Fieldcraft | normal fieldcraft leves not done; Miner, Botanist, Fisher |
| 5 | (L) leves | 10 per class − (L) done, × 10 allowances |
| 6 | Payroll | can't be counted yet (needs gil totals); shown as about 1,650 allowances |

A leve is doable when it isn't done and your level is high enough: crafter or gatherer level for phases 3–5, highest combat level for 1–2.

## Story progress (which leves you can take)

Each leve hub opens with a "Leves of …" quest, and each of those needs main story progress first. The game data has 18 of them: the ARR camps, then Ishgard (the Foundation), Kugane, the Crystarium, Old Sharlayan and Tuliyollal (Dawntrail, after "The Rite of Succession"). Leve Mammet assigns every levemete to the unlock quest issued nearest it in the same area, and checks `QuestManager.IsQuestComplete` for each.

- Leves behind a quest you haven't done are never suggested: not in the phases' "doable now", today's leves, the gil leve or the Teamcraft and Artisan lists.
- They still count in the phase totals, and the phase note says how many wait for which quest, e.g. `80 wait for "Leves of Tuliyollal" (Dawntrail, after "The Rite of Succession")`.
- The **Plan** tab says which expansion's leves are open and what opens the next hub: the story quest it needs, or, once that's done, who gives the unlock quest and where (with a map flag).
- The **Checks** tab lists all 18 unlock quests as done, available, or needing a story quest.
- The three starting-city leve quests (Swiftperch, Bentbranch, Horizon) are issued in the cities but cover the camps outside, so they gate nothing here.

Locked leves are also kept off the gil list.

## Today's leves

What to do with the allowances you have now. Leves already in your journal come first. Then come tradecraft leves you can **hand in right now** with what's in your bags, whatever the phase, then leves that need an item on your [use first list](#items-to-use-first), and then new leves from the current phase, up to **Allowances per session** (default 6; 10 in phase 5, where an (L) leve costs 10).

### Repeat turn-ins: Max XP or Achievement only

Some tradecraft leves take 3 turn-ins on one allowance, and some (L) leves take 6. The **Repeat turn-ins** choice on the Today and Crafting tabs says what you want from them. It's one setting for today's leves, the bag plan, the Teamcraft and Artisan lists, the buy list and the material order.

- **Max XP** (default): every turn-in the leve allows. When you hold only some of them, the row turns amber and says how many items are short (`1/3, 6 short`), because handing in early gives up the rest. The crafting and buy lists include the missing ones. A crafter at the level cap gets no XP, so there only the extra turn-ins that pay are planned; finished items no other leve wants are still handed in.
- **Achievement only:** one turn-in per leve. NQ items go first, and the rest of what you hold stays free for other leves.

Whether the plan buys, crafts HQ or crafts NQ is still decided by gil. So is the gil list (phase 6), whichever you choose.

### Ready to hand in

A tradecraft leve is ready when your bags hold enough of its item, in either quality, for at least one turn-in, and you can take it now. Today's leves, the crafting lists and **Plan turn-ins from bag** (Crafting tab) all use the same check.

- Ready leves are ranked by XP per allowance (HQ pays double; every turn-in you hold counts), then gil per allowance. A class at the level cap gets no XP, so there gil decides. The list is grouped by levemete, the best leve's levemete first.
- HQ items are handed in first (NQ first with **Achievement only**, below). One turn-in is never made up of both qualities.
- When two leves want the same item, it's only counted for one of them.
- Today's leves count only the four inventory bags. **Plan turn-ins from bag** also counts your retainers and saddlebag, through Allagan Tools (each retainer as it was the last time you opened it). The levemete only takes items from your bags, so the plan starts with a **Fetch first** list, by retainer, and those rows say `fetch`. Your bags are used first. Retainers' names show once you've used a summoning bell. Items in the Armoury Chest have to be moved by hand; the plan lists those.
- Ready rows show `in bag`, with what handing them in pays. When more are ready than fit in the session, **Show them all** opens the full plan.

| Phase | Picks |
|---|---|
| 1, 2 | Unfinished battlecraft / your GC's company leves, highest level first |
| 3 | With the **material order** (default, see [Materials](#materials-what-to-clear-from-your-bags)): every crafter's unfinished leves in that order, skipping ones you can't take yet. With the level order: the focus crafter's unfinished leves, **lowest level first**: the levemete with the lowest-level leve, then up through the levels. At the same level, leves you can buy items for come before "craft it" ones, then by net gil per allowance |
| 4 | The focus gatherer's unfinished leves. Levemetes with the highest-level leves first; within one, by net gil per allowance |
| 5 | The focus class's (L) leves, cheapest (best net gil) first |
| 6 | The best leve on the plan's gil list that your class level allows, repeated for every allowance in the session |

Every other row shows the level, name, turn-in quality and count (`HQ ×3`, including the repeat turn-ins), and how many you carry (`1/3`, amber when short). HQ turn-ins count only HQ items; NQ ones count both. Hover a row for gil, market price and sales per day; right-click to skip it until the next allowances.

Below the rows, the buy list: **Buy** `2× HQ Gateau au Chocolat ≈ 631 each on Jenova · Siren 4,500` (cheapest world on the data center, then your home world's price), **Craft** for "craft it" items, **Catch** for Fisher leves. Hover for the price date.

### Where the gil numbers come from

The plugin scores every leve itself (`Scorer.cs`, a port of leve-plan's `update.py`). For each tradecraft leve:
- It uses the cheapest listings that cover the turn-in, or the median of recent sales when nothing is listed.
- It compares HQ (double gil) with NQ, and uses an NPC vendor instead of the market's NQ when the vendor is cheaper.
- It counts the repeat turn-ins your [setting](#repeat-turn-ins-max-xp-or-achievement-only) asks for (for the gil list and crafters at the level cap, the ones that pay), gives net and Payroll gil per allowance, and flags "craft it".

- **Crafting:** it also prices crafting the turn-in item. It uses the leve's own crafter's recipe, if your level allows.
  - Each ingredient comes from what you hold first, free: bags, saddlebag, crystals and retainers (through Allagan Tools).
  - The rest come from the cheapest of the market (either quality), an NPC vendor, or crafting it, all the way down.
  - When crafting nets more than buying, the leve is "craft": its cost is the bought ingredients.
  - A craft counts as HQ only when your crafter is 10+ levels above the recipe. Where gil decides the repeats, they're crafted too when each extra one still pays.
  - Ingredient prices (977 items) are fetched on the data center with the turn-ins: about 10 more requests per refresh.

The gil list is the 12 best one-allowance tradecraft leves you can take that sell at least 10 a day. Because you'd repeat a gil-list leve every day, it's ranked on crafting with **nothing** held. Each leve's own row counts everything you hold as free.

Today's buy list shows a **For crafting** block under the Craft lines:
- **Buy** and **Vendor** lines for the ingredients to buy.
- **Craft first** for the intermediates.
- "From what you hold (free)" with a tooltip listing the items.

All of today's crafted leves share one pool of what you hold, so an item is never counted twice. Leve tooltips show the craft cost, the held items it uses, and what buying would cost.

The harness's `--parity` check runs the plugin's scorer and `update.py` on the same frozen price files: every field of all 1,740 rows and the gil list are identical (2026-12-10).

## Materials: what to clear from your bags

The **Materials** tab orders tradecraft leves around the materials they share instead of by crafter, to get old crafting materials out of your bags, saddlebag and retainers.

**Where-used index.** For every unfinished tradecraft leve, Leve Mammet follows the turn-in item down the game's own recipe tree: the leve crafter's recipe for the turn-in, then each ingredient's recipe all the way down. Every item in that tree is a leve material: the turn-in item, intermediates (ingots, lumber, cloth) and raw materials. Crystals, shards and clusters are left out because every recipe uses them. Amounts are for the plan's turn-ins (1 + profitable repeats), crafted from scratch. Unfinished (L) leves count as still to do (a setting).

**What you hold** comes from Allagan Tools over its IPC: bags, saddlebag and every retainer, the same calls Music Mammet uses. Without Allagan Tools only bags and the saddlebag are counted.

**The order** (Tradecraft order in the Materials tab):

| Choice | Each step |
|---|---|
| Retire held materials, fewest leves first (default) | Takes the material you hold that the fewest leves stand between you and, then does every leve that uses it |
| Retire held materials, lowest level first | Takes the material you hold whose last unfinished leve is the lowest level |
| Level order | Today's leves as before: one crafter, levemete by levemete |

Within a step the leves go lowest level first, then the ones using more of what you hold, then net gil, then levemete. Once nothing you hold can be retired, the rest follow the material that retires at the lowest level, preferring leves that bring in the fewest new materials. A material that an unfinished (L) leve also uses can't be retired by normal leves, so it isn't a target. Today's leves (phase 3) and the capped crafting lists both follow the chosen order.

Low-level leves alone free little, because most low-level materials you hold are also used by higher-level leves. Neither material order costs gil compared with the level order. "Fewest leves first" pays more because its leves are higher level.

### Items to use first

**Use these items first** (Materials tab) is a list of items you want used up before anything else. Leves that need one of them, anywhere in the recipe tree or as the turn-in itself, go ahead of the other new leves for as long as your stock lasts. Stock is your bags, saddlebag and retainers (retainers through Allagan Tools). Each leve sets aside what it needs, crafted from scratch, so with 5 of an item and leves that take 2, two leves move up. An item you hold none of, or too few of for any leve, moves nothing up until you get more. They go:

- in today's leves, whatever the phase, and in the capped crafting lists;
- behind leves in your journal and leves you can already hand in;
- item by item, following the order chosen above: the item with the fewest leves left first, or the one whose leves are lowest level (the level order uses this too). The order you list them in doesn't matter.

Copy item names, one per line, and click **Add from clipboard**, or type part of a name and pick it. Names no tradecraft leve uses are left out and shown. The table has what you hold, what the leves left need if everything is crafted from scratch, how many leves are left and how many of them go first; **×** takes an item off. Untick **Do leves that use these items first** to pause the list without losing it. (L) leves aren't moved up.

The list only decides which leves come first. Buying or crafting still goes by gil, and an ingot or cloth you already hold is used before a new one is made from the raw material.

The tab also shows:
- the same gil comparison for your next leves (gross gil per allowance against the level order);
- **Held, but no leve you haven't done uses them**: other recipes, custom deliveries or Grand Company turn-ins may still want them, so it never says they're safe to sell;
- **Next to retire**: the next 25 steps, with what you hold and the leves (grey ones you can't take yet).

### Inks and materials for orchestrion rolls

With [Music Mammet](https://github.com/RancourousIvory/MusicMammet) (0.6.0.0 or later) installed, Leve Mammet asks it which inks and blank rolls your orchestrion rolls take. Several Alchemist leves turn in the same inks, and many leves use the same sands, bloods and logs.

- **Set aside:** the inks and blank rolls for the rolls your faded copies can make now. For ones you're missing, the materials to craft them are set aside too, unless a vendor sells the ink. The Materials tab says how much is set aside; hover for the list.
- What's set aside isn't counted for leves: not as ready to hand in, not as free materials, and not in the material order. So the buy list, craft costs and crafting lists include what the leves need on top.
- Copies kept on retainers or in the saddlebag are set aside before those in your bags, and NQ before HQ.
- **Not called unused:** materials for every roll you haven't learned stay off the "no leve uses them" and Allagan Tools lists, whether or not you have the faded copy. Their tooltip says how many your rolls take.

Turn it off with **Keep what your orchestrion rolls need** on the Materials tab. Without Music Mammet nothing is set aside.

**Tooltip.** Hover any item in a tradecraft leve's tree:
- `Leve material: still needed by 3 leves you haven't done (CUL Lv 15, WVR Lv 20, ALC Lv 22), 12 in all if crafted from scratch. You hold 40 (bags 12, saddlebag 0, retainers 28).`
- `Leve material: no leve you haven't done uses this any more (4 finished leves did). You hold 40 (…). Other recipes may still use it.`

Like Music Mammet, it finds where the tooltip text lives the first time you hover a material, and remembers it.

## Teamcraft and Artisan lists

The **Crafting** tab turns the turn-in items of tradecraft leves into a list import for the [Teamcraft](https://ffxivteamcraft.com) desktop app, an [Artisan](https://github.com/PunishXIV/Artisan) crafting list, or both.

**Plan turn-ins from bag** lists every tradecraft leve you can hand in right now, for all crafters, up to the allowances you have (see [Ready to hand in](#ready-to-hand-in)). Each leve drops off as you hand it in. The game's journal holds 16 leves at a time, so a longer plan takes more than one round. Below it are the turn-in items you hold that aren't in the plan, each with the reason: the leve is done, locked or above your level, you don't have enough, or the item is in your Armoury Chest or saddlebag.

To make a list:

1. Pick what to cover: **Today's leves** (the batch), **One crafter** (every leve for that class you can take now), or **Every crafter**.
   - With **One crafter** or **Every crafter**, **Only as many leves as I can take** (on by default) plans only the leves you'd take next: up to your allowances now (or a number you type; **Use my allowances** goes back to following them). Leves you can already hand in come first, with nothing left to make. The rest are picked in the tradecraft order of today's leves: levemete by levemete, lowest level first, then leves you can buy items for before "craft it" ones, then net gil per allowance. Leves already in your journal are always included and don't count against the cap. Off: every leve you can take now.
   - The line next to the buttons shows how many leves the list covers, how many are in your journal, and their level range.
2. Check the preview: each turn-in item with its crafter and recipe level, how many to make, have/need, and which leves it's for. The **Artisan list** fold shows the Artisan list in craft order, with the raw materials it uses.
3. Export:
   - **Open in Teamcraft app** sends the import to the Teamcraft desktop app (starting it if it isn't running); nothing opens in the browser. **Copy Teamcraft link** copies the `teamcraft://` link instead (paste it into Run, Win+R). In Teamcraft, choose a list (or a new one) and confirm. If the app isn't installed, the tab says so.
   - **Copy Artisan list**, then in Artisan: **Crafting Lists → Import List From Clipboard (Artisan Export)**.

`/leve teamcraft` opens today's leves in the Teamcraft app; `/leve artisan` copies the Artisan list for them (and shows the Crafting tab).

Both use the same leves and settings:

- **Turn-in quality and count** come from the game (CraftLeve sheet) and the leve plan: HQ where the plan says HQ pays, and 1 + the plan's profitable repeat turn-ins. Leves the plan has no data for use HQ (a setting).
- Each turn-in item uses the recipe of the leve's own crafter.
- **Subtract what I carry** (on by default): lists only what's missing. HQ turn-ins count only HQ items. Off: full amounts, and the Artisan list turns on Artisan's "skip items you already have enough of" (that check is all-or-nothing per item, which is why subtracting is the default).
- **Only "craft it" leves**: limits the lists to leves whose item costs far more to buy than the leve pays. With the cap on, only those leves count toward it.
- Only leves you can take now (not done, hub unlocked, class level high enough) and not (L) leves. Recipes above your crafter level are shown in amber.

How they differ:

| | Teamcraft | Artisan |
|---|---|---|
| Format | `teamcraft:///import/` (the desktop app's link; it opens its own `/import` page) + percent-encoded base64 of `itemId,recipeId,amount;…` (amount = items) | Artisan's own export: `NewCraftingList` JSON, `ListItem.ID` = Recipe row, `Quantity` = crafts |
| Intermediates | Teamcraft works them out | **Artisan: craft intermediates too** (on by default) adds every ingredient that has a recipe, deepest first, because Artisan crafts exactly what's listed, in list order. Ingredients use the crafter you have highest above the recipe level |
| HQ | Not marked in the list; the preview shows which need it | Turn-ins that don't need HQ are marked NQ-only, so Artisan may quick-synth them |

## Market prices

The plugin keeps its own prices fresh: your data center (cheapest listing on any world) and your home world (its own price), from Universalis. They default to Aether and Siren; pick yours from the lists in Settings. Switching either one drops the old prices and fetches the new ones.
- **When:** an item is re-fetched when its last fetch is over 3 days old, or 4 hours for items in today's leves, the buy list and the gil list. Only those items are asked for.
- **How:**
  - In the background, one run at a time, never in combat, a duty or a zone change.
  - 100 items per request, one request at a time.
  - A 429 reply waits for its Retry-After (up to 2 minutes).
  - If a request keeps failing, the run stops there. After a failure it waits 15 minutes, then 30, 60 … up to 6 hours.
  - **Refresh all prices now** in Settings ignores the age limits and the back-off.
- **Where:** `%APPDATA%\XIVLauncher\pluginConfigs\LeveMammet\`. It holds `prices.json` and `prices_home.json` (Universalis's own fields) and `price_fetched.json` (when each item was fetched), with the data center and world they belong to in `price_source.json`. It also holds `refresh_log.jsonl`, one line per run: time, items stale and fetched, requests, 429s, errors, and the oldest price before and after.
- **Shown:**
  - The Today tab, the buy-list tooltip and Settings say "Prices as of …" (the **oldest** item's fetch), how many are stale, and the last run's result.
  - Buy-list lines and leve tooltips add "market data uploaded N days ago" when Universalis's data for that item is over a day old: a fresh fetch of a market nobody has looked at is still an old price.

## Allagan Tools: today's craft list

**Allagan Tools craft list** on the Today tab makes a craft list in Allagan Tools called "Leve Mammet: today" and the date, with the items today's tradecraft leves turn in. There's no clipboard step, and Allagan Tools keeps running.

- It has the same turn-in items as the Artisan button: the amounts follow your repeat turn-ins choice, and the Crafting tab's settings for subtracting what you carry and for "craft it" leves apply.
- Allagan Tools works out the ingredients itself, and counts each item down as you craft it.
- Allagan Tools' call has no HQ option. The message after the click says how many items should be HQ; set that on the list in Allagan Tools.
- Clicking again with nothing changed doesn't make a copy. If the plan has changed, you get another list with a number after the name. Leve Mammet never changes or deletes lists, so remove old ones in Allagan Tools.

It was written against Allagan Tools 1.15.1.1.

## Allagan Tools: retired leve materials

**Off by default.** Turn it on in Settings under **Allagan Tools**. It unloads Allagan Tools for about 10 seconds and edits its config file, which Allagan Tools doesn't support, so a future version of it could break the list. It was written against Allagan Tools 1.15.

**Update Allagan Tools list** (Today and Materials tabs, or `/leve allagan`) writes a curated list called "Leve Mammet: retired leve materials" into Allagan Tools. It holds materials you have (bags, saddlebag, retainers) that:
- only finished leves used: no unfinished leve needs them, counting (L) leves if that's ticked in the Materials tab;
- no submersible part (hull, stern, bow, bridge) uses, and aren't Magitek Repair Materials or Ceruleum Tanks, directly or through their recipes (e.g. Dark Matter Cluster, Grade 6 Dark Matter);
- aren't crystals, or draughts and other medicine (Craftsman's Draughts help HQ leve turn-ins).
- aren't one of Dawntrail's 16 top foods or anything their recipes take: the raid foods (Caramel Popcorn, Rock-fisted Popoto Stew and Salad, Rroneek au Gratin, Nachos, Quahog Chowder, Clam Cake, Prune Ponzecake), the crafting foods (All i Pebre, Ceviche, Rroneek Steak, Tsai tou Vounou) and the gathering foods (Goldentail Pie, Cloudsail Meuniere, Nasi Goreng, Stuffed Peppers). That's 70 items with their ingredients. The button's tooltip says how many held items each protected group keeps off.

Hover the button to see the items first. Click it again after turning leves in. Then open the list in Allagan Tools to see where each item is, or make it the active filter to highlight the items in your bags and retainers.

**Why a button and not a live filter:**
- Allagan Tools' own filter conditions ("Is Leve(Craft) Item?", "material in a company craft recipe") can't tell finished leves from unfinished ones.
- Another plugin can't add items to its filters: its IPC only edits craft lists.
- So Leve Mammet writes the list into `InventoryTools.json`. Allagan Tools saves that file when it unloads, so the button unloads it for a moment (`/xldisableplugintemp`), writes the list, and loads it again.
- Dalamud reports "not loaded" as soon as unloading starts, and Allagan Tools saves during shutdown, so Leve Mammet waits until the file has been quiet for 2 s (at least 5 s) before writing. If Allagan Tools doesn't unload within 30 s, nothing is written.
- Whatever goes wrong (an error, a logout, Leve Mammet being turned off), Leve Mammet asks Dalamud to load Allagan Tools again. If it still isn't back after a minute, the status line says to turn it on in `/xlplugins`.
- Allagan Tools' JSON names an item's id `iid` and quantity `qty`. After the reload, Leve Mammet waits for Allagan Tools' own re-save and checks every item id and every other list survived. The status line says "Allagan Tools loaded and saved it", or warns.
- Each write keeps a backup, `pluginConfigs\LeveMammet\InventoryTools.backup-<date-time>.json`; the 5 newest are kept.

## NPC vendors

The plugin reads which items NPC vendors sell for gil (the game's `GilShopItem` sheet) and at what price (`Item.PriceMid`). It buys from a vendor when that's cheaper than the market's NQ. Vendors sell NQ only, so HQ turn-ins still come from the market. `--parity` checks this against XIVAPI: the same 753 turn-in items at the same prices.

- Buy list: **Vendor** lines name the NPC and place; hover for up to 8 vendors, click to flag the first on the map. Market lines add "· vendor 732" when a vendor sells the item for more.
- Leve tooltips say "NPC vendor 1,234 each (cheaper than the market): Faezghim, Limsa Lominsa Lower Decks (6.5, 12.0)", or "An NPC vendor sells it NQ for 732" when the market wins.
- Where vendors stand comes from the local game files: shops opened directly or through menus (TopicSelect, PreHandler, CustomTalk), with the NPC's position from the Level sheet.

Checked 2026-12-10 (`dotnet run --project tests/LeveHarness -- --vendors`):
- 753 of 980 turn-in items are sold in gil shops, and the plan buys 367 leves' items from a vendor. Example: Bluespirit Headgear of Casting, 620,000 on the market vs 23,106 at a vendor.
- The plugin places 592 of the 753 at an NPC on the map. For 158 more, it knows the NPC but not where they stand, because the zone layout files place them, not the Level sheet. Examples: Godgyth, Independent merchant, Junkmonger. Those show the name without a map flag.
- 3 (Hi-Potions of Strength, Dexterity and Mind) are in shops no NPC opens; the plan buys none of them from a vendor.
- Example: Hard Leather Grimoire is 732 gil at vendors (Faezghim in Limsa Lower Decks, Jealous Juggernaut in Ul'dah) but 20 on the data center's market, so the plan still says market and shows the vendor price beside it.

## Who gives a leve, and who takes it

The game data has no "giver" field. `Leve.LevelLevemete` is the NPC you **hand the leve in to**. For battlecraft leves that's also the levemete, but for every tradecraft leve and the 120 fieldcraft leves with a turn-in item, it's the client. For example, Better Four Eyes than None is given by Totonowa in Horizon (Western Thanalan 23.2, 16.6) and handed in to Roarich in Ul'dah.

So Leve Mammet ships a giver table, `LeveMammet/givers.json` (FFXIVCollect's issuer and location for every leve, plus fieldcraft turn-in items), and places each giver where that NPC stands in the game data. Tooltips say "from Totonowa …" and "Hand in to Roarich, Ul'dah". Batches group by giver, and unlock quests follow the giver's zone.

After a patch adds leves, run `dotnet run -c Release --project tests/LeveHarness -- --update-givers` and rebuild. It rewrites `givers.json` from FFXIVCollect's leve list. Until then, a new leve shows its hand-in NPC.

`dotnet run --project tests/LeveHarness -- --issuers` checks this. As of 2026-12-10: all 1,740 leves match FFXIVCollect's giver, zone and coordinates (within 0.6), 1,240 were moved from the hand-in NPC, and every giver was found in the game's NPC positions. The Consolegames wiki agrees for the example: quest-giver Totonowa, leve target Roarich.

## Language support

English game clients only, for now. Want another language? [Open an issue](https://github.com/RancourousIvory/LeveMammet/issues/new) and say which one you play in.

## Install

Leve Mammet isn't in the official Dalamud plugin list. Add the custom repository for all Mammet plugins instead:

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this URL into an empty row, click **+**, tick **Enabled**, and **Save**:
   ```
   https://raw.githubusercontent.com/RancourousIvory/MammetPlugins/main/repo.json
   ```
3. Type `/xlplugins`, search for **Leve Mammet** and install it. Updates arrive through the plugin installer like any other plugin.

Custom repositories aren't reviewed by the Dalamud team. Only add repositories you trust.

## Building from source

1. Build: `dotnet build -c Release` in `LeveMammet/` (needs the .NET 10 SDK and XIVLauncher installed).
2. In game: `/xlsettings` → **Experimental** → **Dev Plugin Locations** → add
   the full path to `LeveMammet\bin\Release\LeveMammet.dll` in your clone → Save.
3. `/xlplugins` → **Dev Tools** → **Installed Dev Plugins** → enable **Leve Mammet**.

After a rebuild, disable and re-enable the plugin (or turn on auto-reload in the dev plugin list).

## Releasing

First add a `## <version>` section to [CHANGELOG.md](CHANGELOG.md) saying what changed for players. They see it in Dalamud's plugin installer, and a release without one fails.

Push a version tag such as `v0.1.0.0`. The Release workflow builds the plugin with that version, attaches `latest.zip` to a GitHub release, and updates `repo.json` on `main`.

## Checking outside the game

`tests/LeveHarness` runs everything on the installed game data and a frozen copy of market and vendor prices, FFXIVCollect's leve list and a made-up set of done leves (`tests/LeveHarness/fixtures`). It prices every leve with the plugin's `Scorer` first (`scored.json`), then checks the leve table against FFXIVCollect and runs the phases, today's batch for every phase, Teamcraft links and Artisan lists:

```
dotnet run -c Release --project tests/LeveHarness
```

| Flag | Checks |
|---|---|
| `--repeats` | Both repeat turn-in settings on a made-up bag: turn-in counts, XP and gil against the raw sheets, and that crafting the list lets every leve be handed in in full. `--turnin` runs it on your own bag too |
| `--turnin <file>` | What can be handed in from a saved bag, against the raw CraftLeve sheet. The bag file is your own and isn't in the repository: `{"items":[{"id":1603,"hq":true,"qty":3,"place":"bags"}],"undone":[148]}`, where `undone` takes leves off the made-up done set |
| `--usefirst [file]` | The use-first list: pasted names, that leves using a listed item go first in each phase and crafting list only as far as the stock goes, behind the journal and ready leves. The optional file has your own item names, one per line |
| `--rolls` | What orchestrion rolls set aside on made-up holdings: missing, held and vendor inks, an ink used in another ink, quality and place, an ink leve that's ready, and a crafted leve's materials |
| `--parity` | Plugin scorer vs leve-plan's `update.py` on the same files (`fixtures/plan_update_py.json`): all 1,740 rows, 25 fields, and the gil list identical. Game vendor prices vs XIVAPI: identical |
| `--prices` | Stale count shown = items fetched: 15/15 |
| `--craft` | Buying vs crafting (held free) for every leve, the gil list before and after, Big Brush trees, the shared held pool |
| `--fetch-ingredients` | Live: re-fetches ingredient prices into `fixtures/ingredients.json` |
| `--fetch-test` | Live Universalis fetch of five items with the plugin's client |
| `--issuers` | Every giver's name, zone and coordinates vs FFXIVCollect: 1,740/1,740 |
| `--vendors` | Vendor NPCs found for vendor-sold items |
| `--materials` | Where-used index, brute force, Teamcraft comparison, inventory snapshot. Set `LEVE_CHARACTER` (`Name@World`, also in your `game_done.json`), `TEAMCRAFT_DATA` and `LEVE_SNAPSHOTS` first |
| `--allagan` | The Allagan Tools list, written into a copy of your own Allagan Tools config |
| `--artisanlist` | Today's crafts sent to a stand-in for Artisan's lists: order, repeat clicks, changed plans, and Artisan missing |
| `--craftlist` | Today's items sent to a stand-in for Allagan Tools' craft lists: amounts, repeat clicks, partly crafted lists, and Allagan Tools missing |
| `--update-givers` | Rewrites `givers.json` from FFXIVCollect |

As of 2026-11-21, all 1,740 FFXIVCollect leves match the game's `Leve` rows by id, name and class. The sheet has 17 more rows that no levemete offers (several still have Japanese placeholder names), and `LeveData.Unused` leaves them out.

## License

Leve Mammet is licensed under the [GNU Affero General Public License v3.0](LICENSE).
