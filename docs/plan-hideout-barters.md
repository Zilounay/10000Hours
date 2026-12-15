# 10000 Hours — Hideout, crafts, barters, trader levels, "Name this item", weights page (T42–T57)

Status: APPROVED by Gil on 2026-12-15 with the changes in "Decisions of Gil" below. Where this file still contradicts that section, the section wins.

**How to run this batch.** Same as the rework: the coordinator hands each ticket to `ticket-haiku|sonnet|opus` and tracks it in `docs/rework-progress.md`. The agents' instructions point at `docs/rework-plan.md`, so the coordinator's prompt must say: *"Your ticket is T<n> in `docs/plan-hideout-barters.md`. Also read "Key rules" and "Data contracts" in `docs/rework-plan.md`."* Add one line under "Tickets" in `rework-plan.md` that points here. Tickets in the same wave run in parallel, so run each agent in its own git worktree (`isolation: "worktree"`). The catalog DB is git-ignored: a worktree has none, so for `sample`/`export` checks pass `--Catalog:DatabasePath=<absolute path of main's App_Data/10000Hours.db>`.

## Decisions of Gil (2026-12-15) — override everything below
- **No boss questions at all.** The `bosses` category, T52, `bosses.json`, mob portraits, `mob`/`boss-spawn` feed records and the `maps` download are all dropped.
- **Trader levels:** no money requirement. Two kinds: reputation (e.g. 0.20, 0.35, 2.70) and required player level.
- **Name this item:** misspellings, look-alikes that exist in the game, real-brand traps, and items that are simply similar all allowed (see 3.5).
- **Weights:** table in section 4, revised to sum 48 (no `bosses`). Plus a new page, **T57**: a "Questions Weights" link in the footer of every page, opening a page with a table of all categories, their weight and share.
- Blockers 1, 2, 5, 6, 7, 8, 11, 12 and the rest: defaults accepted (Gil answered "Okay"/"Sure").
- Coordinator rule: no ticket is merged to `main` before its tests pass; subagents cannot spawn subagents, so the main session dispatches from this file.


## 1. Objective and scope

Add five question categories from Tarkov.dev data. Gil asked for all of them:

- `hideout`: what it takes to build a station level (items, money, trader level, skill).
- `crafts`: recipes, including "What do these components craft into?" with the "This is not a valid craft" trap.
- `barters`: what a barter gives, and what it costs.
- `trader-levels`: what reputation and player level each loyalty level needs (no money).
- `item-names`: "Name this item", with misspelled or look-alike real names.

Then rebalance `Questions:Weights` so the new categories are asked and the old ones are asked less often, with none turned off.

**Out of scope:** PvE data (we use `regular/` = PvP, as today); Scav Case rewards; hideout bonuses and construction time; craft time with the Hideout Management bonus (base durations only); WoW; any change to the round math, the vote room or published hours.

## 2. Feed findings (downloaded 2026-12-15 from `https://json.tarkov.dev/regular/*`)

Every file is `{ data, translations }`. Names are translation keys, resolved with the `_en` files (`items_en`, `hideout_en`, `traders_en`, `maps_en`), as the quest sync already does.

| Feed | Real fields | Usable | Notes |
|---|---|---|---|
| `hideout` (80 KB) | `data.{stationId}`: `name` (key), `normalizedName`, `levels[]`: `level`, `constructionTime` (s), `itemRequirements[{item,count,attributes.foundInRaid}]`, `stationLevelRequirements[{station,level}]`, `traderRequirements[{trader,requirementType:"level",compareMethod:">=",value}]`, `skillRequirements[{skill,level}]`, `bonuses[{type,…}]` | 26 stations, 68 levels. **290 item rows** (117 items, counts 1–25), **28 money rows** (25 roubles, 2 euros, 1 dollars; 2,000 to 8,500,000) | **Trader requirements on only 5 levels**: Weapon Rack 1 (Mechanic 2), Gear Rack 1/2/3 (Ragman 2/3/4), Heating 3 (Ragman 2). **Skill requirements on only 9**: Library 1 Hideout Management 5, Heating 2 Endurance 1, Vents 3 Strength 2, Security 2 Endurance 2, Water Collector 2 Attention 3, Medstation 2 Health 2, Medstation 3 Vitality 3, Nutrition Unit 3 Metabolism 3, Intelligence Center 2 Attention 3. Skill names come from `hideout_en` (`HideoutManagement` → "Hideout Management"). Defective Wall 1–3 need nothing |
| `crafts` (98 KB) | `data[]`: `id`, `station`, `level`, `duration` (s), `requiredItems[{item,count,attributes.tool/functional}]`, `requiredQuestItems[]`, `gameEditions[]`, `taskUnlock`, `productItem{item,count}` | 214 crafts. **191 usable** (Workbench 84, Lavatory 41, Medstation 27, Nutrition Unit 19, Intelligence Center 16, Water Collector 3, Booze 1) | Excluded: quest items (11), edition-only (1), fractional counts (Water Collector `0.66x` filter), no inputs (Bitcoin Farm), BattlePass/locked crates. 203 products; **11 products have two recipes** (Gunpowder "Hawk", Weapon parts, Printed circuit board, Bottle of water, Emergency Water Ration, Aquamari, crates, one exact duplicate). **4 products are weapon presets** ("… Default", map them with `properties.baseItem`). 31 are quest-locked (kept). Inputs per craft: 1–7. Durations 1 min–132 h, 140 distinct values |
| `barters` (288 KB) | `data[]`: `trader`, `minTraderLevel`, `requiredItems[{item,count,attributes.minLevel}]`, `offeredItem{item,count}`, `taskUnlock`, `buyLimit`, `restockAmount` | 888 barters: **Ref 398 (GP coin, Arena: excluded)**, 490 others, **476 after removing exact duplicates**. Mechanic 108, Prapor 74, Therapist 70, Ragman 68, Jaeger 66, Peacekeeper 63, Skier 41 | 426 of 451 input sets give one single item at their trader. **430 trader+item pairs have one recipe** (376 with ≤2 input kinds). 134 offers are weapon presets. 13 dogtag barters (`minLevel`): excluded. Recipe as text: median 29 characters, p90 68 |
| `traders` (59 KB) | `levels[]`: `level`, `requiredPlayerLevel`, `requiredReputation`, `requiredCommerce`, `payRate`, `insuranceRate`, `repairCostMultiplier` | 7 traders × LL2–LL4 = **21 subjects per kind** | **`requiredCommerce` is 0 for every trader and level.** The wiki agrees (Prapor's table: level and reputation only, LL2 6/0.70, LL3 21/2.70, LL4 36/7.90). Since 1.0 there is no money requirement. Excluded: Fence (L0–L2, reputation 6), Ref, and the one-level traders (Lightkeeper, Taran, BTR Driver, Radio station, Mr. Kerman, Voevoda, Survivor) |
| `items` (17 MB, already downloaded by `sync`) | `image512pxLink`, `baseImageLink`, `gridImageLink`; presets: `properties.baseItem` | — | **The tile picture we use prints the short name** ("AKS-74U", "Tetriz"), so "Name this item" would show its own answer. It must use `image512pxLink`, which has no text |

**What the feeds can NOT support, and the fallback:**
- **Money requirement for trader levels:** it is gone from the game (feed 0, wiki has no column). Fallback: ask the **player level** a loyalty level needs (`requiredPlayerLevel`). Money is dropped.
- **Yes/no "Is X an ingredient of Y?":** the client and the archive accept exactly 4 answers. It becomes "Which of these is an ingredient of this at the [Station]?" (one right item out of four).
- **Trader and skill requirements of hideout levels:** these are tiny pools (5 + 9). They are asked as one kind, so they come up less often.

## 3. Design decisions

### 3.1 Storage and loading (T42)

- One new table, `FeedRecords (Kind, Key, Json, SyncedAtUtc)` with primary key (Kind, Key). Kinds: `hideout-level`, `craft`, `barter`, `trader-level`, (no mob or boss kinds). The JSON is a normalized record with catalog page IDs, matched at sync time with `FeedItemMatcher.PageIdFor`. A preset maps to the page of its `baseItem`, and money maps to a currency code. Each kind is replaced in one transaction. A failed or empty feed keeps the old rows and only warns (same as the quests).
- In the same migration, `ExtraImages (Key, SourceUrl, StorageKey, …)` for pictures that are not an item's tile. Key: `clean:{pageId}`. Doing both tables in one migration avoids two migrations on parallel branches (`CatalogDbContextModelSnapshot.cs` conflicts).
- `QuestionCatalog` gets typed lists: `HideoutLevels`, `Crafts`, `Barters`, `TraderLevels`. A record whose inputs or product don't match an active item that is in use (`PageSkipRules.IsNeverUsedType`) is still loaded, but flagged `Usable = false`. The invalid-craft check needs **all** crafts, so nothing is dropped at load time.

### 3.2 Data contract (T43 generator, T44 web)

The round gets one optional field, `recipe`. It is absent or null for every other question, and hours published before it don't have it:

```json
"recipe": [
  { "label": "Pack of sugar", "count": 2, "image": "images/123.webp?v=1f0c9a3e", "tool": false },
  { "label": "Screwdriver",   "count": 1, "image": "images/456.webp?v=7be2d410", "tool": true }
]
```

- At most 7 entries, in feed order. `count` is a whole number. `tool: true` means the item is not used up (feed `attributes.tool`/`functional`). When a recipe is set, the round's `image` and `itemName` are null.
- One new image path form, still relative with the `?v=` hash: `images/{pageId}-clean.webp` (no short-name text). The contract's rules for `image` don't change.
- "Name this item" answers are text only: `image: null`, and `itemName` is null.
- Generator: `RecipePart(Label, Count, ItemPageId?, IsTool)`, `GeneratedQuizQuestion.Recipe`, `GeneratedQuizQuestion.QuestionImageKey` and `QuizAnswerOption.ImageKey` (for `clean:`; wins over the page id). **`Identity` must also include the image key and the recipe.** Otherwise every "What do these components craft into?" (same text, `itemName` null) counts as one question, and an hour gets only one of them.
- Web: render `recipe` in the question card as a wrapping row of tiles with a "×2" badge and a small "tool" tag. Render it in the archive too. Show the "This is not a valid craft" answer without a picture next to answers that have one. **Release order:** the web change must be live before the first hour with a recipe is published (as in T27).

### 3.3 Categories, kinds, leak and wrong-answer rules

The money texts and "never show a trader's loyalty level" stay as they are for price questions. **Exception (blocker B2):** `hideout` trader requirements and `trader-levels` must name a loyalty level.

| Key | Kind | Text (default, blocker B6) | Pool | Wrong answers / leak rules |
|---|---|---|---|---|
| `hideout` | build-count | "How many of these do you need to build the Medstation level 2?" (`itemName` = item) | 290 | Real hideout counts of the same item first, then the nearest values that exist in the hideout (`OnlyExistingValues` style: 1,2,3,4,5,6,8,10,12,15…). Skip when the name or short name shows the number |
| | build-money | "How many roubles does it cost to build the Stash level 3?" (no picture) | 28 | Other money amounts in the same currency, formatted like prices ("150,000 ₽") |
| | build-requirement | "What trader loyalty level do you need to build the Gear Rack level 2?" / "What skill level do you need to build the Medstation level 3?" | 5 + 9 as one kind | Trader: mix traders and levels (right Ragman LL3 → Ragman LL2, Ragman LL4, Mechanic LL3). Skill: the right skill at other levels plus other hideout skills ("Vitality 3" → "Vitality 2", "Health 3", "Metabolism 3") |
| `crafts` | craft-into | "What do these components craft into at the Workbench?" + `recipe` | ~180 recipes that give one product | See 3.4. Answer 4 is always "This is not a valid craft" |
| | ingredient | "Which of these do you need to craft this at the Lavatory?" (`itemName` = product) | 191 | Right: one consumed input (never a tool). Wrong: inputs of other crafts at the same station that are no input of **any** recipe of this product. Leak: skip when the product's name contains the input's name or the reverse, or when they share a variant key |
| | ingredient-count | "How many of these does it take to craft 3x Can of condensed milk at the Nutrition Unit?" (`itemName` = input) | ~500 input rows | Counts that exist among the station's inputs, nearest first. Not for tools, and not for a product with two recipes that differ in this count |
| | craft-time | "Which of these Workbench crafts takes the longest?" / "…the shortest?" (answers: product name + picture; at the reveal: "1 h 44 min") | per station | Same station, products with one recipe only, durations at least 5% apart, `AnswerPicker` tiers |
| `barters` | barter-gives | "What can you barter for these at Prapor?" + `recipe` | 426 input sets | Right: the only item those inputs give at that trader. Wrong: other barter offers of the same trader, preferring the same type. Never an item that a recipe with the same inputs also gives. Skip dogtags, presets whose base has two presets at the trader, and items whose name contains an input's name |
| | barter-costs | "What is the barter for this at Prapor?" (`itemName` = offered item; answers are recipe text such as "2x Broken LCD", with the main input's picture when there is one input kind) | 376 (≤2 input kinds, label ≤60 characters) | One answer is the right recipe with a changed count. Two are real barters of other items at the same trader with the same number of input kinds. Each is checked to be no recipe of this item at this trader. Pairs with two different recipes are skipped |
| `trader-levels` | reputation | "What reputation do you need for loyalty level 3 with Prapor?" ("2.70") | 21 | Other traders' values at the same level, then steps of 0.1. Two decimals |
| | player-level | "What player level do you need for loyalty level 4 with Mechanic?" | 21 | Other traders' values at the same level, then ±1–3 |
| `item-names` | name-this | "What is this item called?" (clean image, `itemName` null, text answers; the reveal detail shows the full name) | ~150–250 | 3.5 |

All categories follow T25: at least 2 known items among four item answers where the pool allows it, never two colour variants, and obscure subjects about 1 in 15.

**Families** (`QuestionWeights.Families`): add `["hideout","crafts","barters"]` (they look alike: recipes and counts) and put `trader-levels` with the money family: `["trader-buys","trader-sells","trader-levels"]`.

### 3.4 "What do these components craft into?" and invalid crafts (T50)

- **Subjects:** usable crafts whose multiset of inputs (feed item id → count, tools included) belongs to no other craft in the **whole** crafts feed. A crafts list where two crafts share the multiset makes that recipe ambiguous.
- **Valid or invalid:** decided by the round's seeded random number. **1 in 4 is invalid** (`InvalidShare = 0.25`, a constant).
- **Valid:** the shown recipe is real. Answers: the real product, 2 distractors and "This is not a valid craft" (always answer 4, not shuffled). Distractors are products of other crafts at the same station, preferring the same type as the product, then products that share an input with this recipe. `AnswerPicker` applies its tier rules.
- **Invalid:** take a real craft and make **one** mutation, chosen at random:
  1. **Count:** one consumed input ±1 or ×2 (never 0; tools stay at 1).
  2. **Swap:** replace one input (or tool) with an item of the same wiki type. Prefer an item used in another craft of the same station; it may not be in the recipe already, and may not be a colour variant of the removed item.
  3. **Drop/add:** remove one input (only when there are 3 or more) or add one input used elsewhere at that station.
- **Verification (must hold or the mutation is retried; after 5 failures the turn falls back to the valid question):** the mutated multiset (feed id → count, tools included) differs from **every** craft in the raw crafts feed, at all stations and levels, including the crafts that are not asked (quest, edition and fractional ones). Unit tests also check this for every invalid recipe the generator makes from the real sample feed.
- **Answers when invalid:** the original product (the trap), 2 distractors as above, and "This is not a valid craft" as the right answer. **Reveal detail** on the right answer says what changed, in at most 60 characters: "Needs 2x Pack of sugar, not 3x" / "Needs Power cord, not Bundle of wires" / "Missing: Insulating tape" / "Not in it: Magnet".
- The text names the station. That is fair, and tools already hint at it.

### 3.5 "Name this item" (T53)

**The picture:** always the clean `image512pxLink` (`clean:{pageId}`). The tile prints the short name, which is the answer.

**Who can be the subject (automatic, with the curated file `item-names.json` on top):**
- Allowed types: all firearm types, Electronics, Valuable(s), Household item, Building material, Medical supply, Tool(s), Flammable material, Energy element, Info item, Other, Food, Drink, Medkit, Backpack, Helmet, Armor vest, Armored chest rig, Headset, Night vision device, Thermal vision sight, Scope, Assault scope, Reflex sight, Compact reflex sight, Suppressor, Foregrip, Tactical combo device.
- Never (the "looks like 90 others" rule): Mount, Iron sight, Handguard, Barrel, Gas block, Receiver, Dust cover, Charging handle, Auxiliary part, Magazine, Muzzle adapter, Flash hider/muzzle brake, Pistol grip, Stock, Chassis, Slide, Bipod, Helmet mount, Head Mount, armor plates, rounds, Mask, Cap, Hat, Beanie, Bandana, Goggles, Visor, Injector, Container, Secure container. Also name patterns `*rail*`, `*mount*`, `*adapter*`, `*picatinny*`, `*cover*`, `*plate*`, `*ring*`, `*panel*` (the deny list lives in the file, so Gil can extend it).
- Tier Known (curated entries may be Familiar). No item with colour variants (`VariantKey` shared). No item whose short name another item also has (MDR, Desert Eagle L5, WD-40), and none whose look-alikes differ only by caliber (Vector 9x19 / .45).

**Two answer modes (no change to the data contract):**
- **Look-alike:** 3 other real names. Curated, or automatic: the 3 nearest short names by edit distance (≤ max(1, length/3)) among the allowed types. Other types are allowed, because the picture decides ("SR-25" vs "SR-2M", "SR-3M", "SR-1MP"). Weapons use the short name as the label, everything else the full name. With fewer than 3 look-alikes, misspellings fill the rest.
- **Misspelling:** the right name plus 3 wrong spellings of its most distinctive word. Curated, or generated by these rules: swap two neighbouring inner letters, double or drop a letter, swap a vowel (a/e, i/y, o/u), confusable letters (O/Q, C/K, ph/f, x/ks). A wrong spelling must not equal any real item name or short name (ignoring case, spaces and hyphens) and must be 1–2 edits from the right one. Short weapon names (≤4 characters) use look-alike only. Real-brand traps (Zippo, Marlboro, Rolex…) are allowed as curated wrong spellings.
- A command `dotnet run -- name-candidates` prints the full pool (item, mode, the four labels) for Gil's review.

**Starting list for `item-names.json`** (derived from the real catalog; every right name and every look-alike exists in the game, checked against `items_en`):

| # | Right answer | Mode | Wrong answers |
|---|---|---|---|
| 1 | AKS-74U | look-alike | AKS-74UN, AKS-74UB, AKS-74 |
| 2 | AKM | look-alike | AKMN, AKMS, AKMSN |
| 3 | AK-74N | look-alike | AK-74, AK-74M, AKS-74N |
| 4 | AK-104 | look-alike | AK-102, AK-103, AK-105 |
| 5 | MP-155 | look-alike | MP-153, MP-133, MP-18 |
| 6 | MP7A1 | look-alike | MP7A2, MP5K-N, MP9 |
| 7 | MP9-N | look-alike | MP9, MPX, MP5 |
| 8 | PKP | look-alike | PKM, RPK-16, RPD |
| 9 | RPDN | look-alike | RPD, RPK-16, PKM |
| 10 | SR-25 | look-alike (other types) | SR-2M, SR-3M, SR-1MP |
| 11 | SV-98 | look-alike | SVDS, SVT-40, AVT-40 |
| 12 | PP-91 Kedr | look-alike | PP-91-01 Kedr-B, PP-9 Klin, PP-19-01 |
| 13 | M16A2 | look-alike | M16A1, M4A1, M1A |
| 14 | M1911A1 | look-alike | M45A1, M1A, M9A3 |
| 15 | UZI PRO SMG | look-alike | UZI PRO Pistol, UZI, MP9 |
| 16 | ComTac VI | look-alike | ComTac II, ComTac IV, ComTac V |
| 17 | Desert Eagle Mk XIX | mixed | Desert Eagle L5, Desert Eagle L6, Desert Eagle Mk XIV |
| 18 | Zenit RK-2 (foregrip, Gil checks) | look-alike | RK-0, RK-1, RK-6 |
| 19 | Military COFDM Wireless Signal Transmitter | misspelling | Military CQFDM…, Military CODFM…, Military COFMD… |
| 20 | Ophthalmoscope | misspelling | Opthalmoscope, Ophtalmoscope, Ophthalmascope |
| 21 | Virtex programmable processor | misspelling | Vertex…, Virtix…, Virtek… |
| 22 | Tetriz portable game console | misspelling | Tetris…, Tetrix…, Tertiz… |
| 23 | Roler Submariner gold wrist watch | brand trap | Rolex…, Roller…, Roler Submarine… |
| 24 | Malboro Cigarettes | brand trap | Marlboro…, Malborro…, Mallboro… |
| 25 | Wilston cigarettes | brand trap | Winston…, Wilson…, Wilstone… |
| 26 | Zibbo lighter | brand trap | Zippo…, Zibo…, Zybbo… |
| 27 | Crickent lighter | brand trap | Cricket…, Krickent…, Crickett… |
| 28 | Can of Majaica coffee beans | brand trap | …Jamaica…, …Majaika…, …Maijaca… |
| 29 | Bottle of Dan Jackiel whiskey | misspelling | …Dan Jackiels…, …Don Jackiel…, …Dan Jakiel… |
| 30 | Tube of Poxeram cold welding | misspelling | …Poxaram…, …Proxeram…, …Poxeran… |
| 31 | Shustrilo sealing foam | misspelling | Shustrillo…, Shustrila…, Shuztrilo… |
| 32 | Ortodontox toothpaste | misspelling | Orthodontox…, Ortodentox…, Ortodontix… |
| 33 | Schaman shampoo | misspelling | Shaman…, Schamann…, Chaman… |
| 34 | KEKTAPE duct tape | misspelling | KEKTAP…, KEKETAPE…, KECKTAPE… |
| 35 | Mk-18 Mjölnir | misspelling | Mk-18 Mjolnir, Mk-18 Mjölner, Mk-18 Mjölnyr |
| 36 | VPO-215 Gornostay | misspelling | …Gornostai, …Gornostaj, …Gornastay |
| 37 | Velociraptor | misspelling | Velocirapter, Velociraptr, Velosiraptor |
| 38 | Geiger-Muller counter | misspelling | Geiger-Mueller…, Gaiger-Muller…, Geiger-Muler… |
| 39 | NIXXOR lens | misspelling | NIXOR…, NIKXOR…, NIXXON… |
| 40 | Tamatthi kunai knife replica | misspelling | Tamathi…, Tamatti…, Tamatthy… |
| 41 | Viibiin sneaker | misspelling | Vibiin…, Viibin…, Viiibin… |
| 42 | Axel parrot figurine | misspelling | Alex…, Axl…, Axell… |
| 43 | Clin window cleaner | misspelling (real word trap) | Klin… (as in PP-9 Klin), Cline…, Clinn… |

### 3.6 Code layout (to keep parallel tickets apart)

One source file per category in `Questions/Sources/`: `HideoutSource.cs`, `CraftSource.cs` (+ `InvalidCrafts.cs`), `BarterSource.cs`, `TraderLevelSource.cs`, `ItemNameSource.cs` (+ `ItemNameCandidates.cs`, `item-names.json`). T45 creates them as empty stubs and registers them, so later tickets edit only their own files. New test helpers go in each ticket's own test file. Only T42 and T54 edit `TestCatalog.cs`.

## 4. Weight rebalance

Today: sum 34, one cycle = 11 min 20 s. New: **sum 48**, one cycle = 16 min. Every old weight stays the same except the two money categories (3 → 2), because `barters` and `trader-levels` add trader content of their own. Everything Gil set keeps its order and none is turned off. The old ones lose about a third of their share; together they go from 100% to about 67%.

| Key | Old weight | Old share | New weight | New share | Per hour (avg) |
|---|---|---|---|---|---|
| `ammo` | 5 | 14.7% | 5 | 10.4% | 18.8 |
| `parts` | 5 | 14.7% | 5 | 10.4% | 18.8 |
| `quests` | 3 | 8.8% | 3 | 6.3% | 11.3 |
| `armor` | 3 | 8.8% | 3 | 6.3% | 11.3 |
| `trader-buys` | 3 | 8.8% | 2 | 4.2% | 7.5 |
| `trader-sells` | 3 | 8.8% | 2 | 4.2% | 7.5 |
| `slots` | 2 | 5.9% | 2 | 4.2% | 7.5 |
| `weapons` | 2 | 5.9% | 2 | 4.2% | 7.5 |
| `caliber` | 2 | 5.9% | 2 | 4.2% | 7.5 |
| `supplies` | 2 | 5.9% | 2 | 4.2% | 7.5 |
| `ammo-other` | 2 | 5.9% | 2 | 4.2% | 7.5 |
| `weight` | 1 | 2.9% | 1 | 2.1% | 3.8 |
| `loot-xp` | 1 | 2.9% | 1 | 2.1% | 3.8 |
| `parts-other` | 0 | 0% | 0 | 0% | 0 |
| `item-names` | — | — | 4 | 8.3% | 15.0 |
| `crafts` | — | — | 4 | 8.3% | 15.0 |
| `hideout` | — | — | 3 | 6.3% | 11.3 |
| `barters` | — | — | 3 | 6.3% | 11.3 |
| `trader-levels` | — | — | 2 | 4.2% | 7.5 |
| **Sum** | **34** | 100% | **48** | 100% | 180 |

(`bosses` was removed by Gil.) Why: the new categories with large pools (`item-names` ≥150 subjects, `crafts` ~700 subject rows) get the high weights. The tiny pools (`trader-levels` 42) stay low, so a subject comes back about every 5 h, not every hour. Ammo and parts remain the top two. If `item-names` ends up with fewer than 150 subjects (T53 reports the size), use 3 there and 6 for ammo.

## 5. Tasks

Commands for every generator ticket: `dotnet build` and `dotnet test` at the repo root (`TenThousandHours.sln`). Web tickets also run `npm test` in `/web`. Check the exit status, never piped through `grep` (T41 note). Every ticket: branch `rework/T<n>` from `main`, commit, don't merge.

**Waves** (tickets in a wave run in parallel, each in its own worktree):
1. T42, T44, T45 (wave 1)
2. T43, T46, T47, T48
3. T49, T51, T53 (T52 removed)
4. T50, then T54, then T55 and T57 (T57 may run beside T55)
5. T56

**Same-file conflict risks:**
- `QuestionWeights.cs` and `appsettings.json`: T45 and T54. Sequential, so no conflict.
- `TestCatalog.cs`: T42 and T54.
- `CatalogDbContext.cs`: T42 only, but it holds Gil's uncommitted blank line (B1).
- `web/public/game.html` and `app.css`: T44, which overlaps Gil's uncommitted web edits (B1).
- `CraftSource.cs`: T49 and then T50 (sequential).
- `QuizQuestionGenerator.cs`, `RoundExporter.cs`, `QuestionLookup.cs`: T43 only.
- `ItemImageSync.cs` and `CatalogSyncJob.cs`: T42 (sync call) and T46. Sequential through the waves.

### T42 — Feed data for hideout, crafts, barters, trader levels (ticket-sonnet, model: Sonnet, effort high)
- Branch `rework/T42`. Depends on: nothing.
- Files: `Data/CatalogEntities.cs`, `Data/CatalogDbContext.cs`, a new migration (`dotnet tool run dotnet-ef migrations add GameDataFeeds`), new `Services/TarkovGameDataSyncClient.cs`, `Services/CatalogSyncJob.cs` (call it after the quests in `sync`/`import`), `Program.cs` (command `gamedata`), `Questions/QuestionCatalog.cs` (typed records + loading), `tests/…/GameDataSyncTests.cs`, `TestCatalog.cs` (builders).
- What: 3.1. Download through `TarkovFeedSource.GetDocumentAsync`: `regular/hideout`, `hideout_en`, `crafts`, `barters`, `traders`, `traders_en` (no maps). Keep the raw feed item IDs next to the page IDs (T50 needs them). Exclude Ref barters at load time, not at storage.
- **Done when:** tests over small JSON fixtures cut from the real feeds (put them in `tests/…/Fixtures/`) cover the field names in section 2, the preset→base mapping, money, the `_en` names, a failed feed keeping old rows, and `Usable=false`. Locally, `dotnet run -- gamedata` against the real DB stores 68 levels, 214 crafts, 888 barters, 16 traders (±patch drift), and the report says so.

### T43 — Recipe and picture keys in the hour file (ticket-opus, model: Opus, effort high)
- Branch `rework/T43`. Depends on: T42 (the `ExtraImages` entity).
- Files: `Questions/QuizQuestionGenerator.cs` (records, `Identity`), `Questions/QuestionAnswers.cs` (a helper that keeps the last answer fixed), `Services/RoundExporter.cs` (`recipe`, resolving `clean:` keys, copying those files), `Services/QuestionLookup.cs` and `sample` (print the recipe), `docs/rework-plan.md` (the "Data contracts" section only), `tests/…/RoundExporterTests.cs`, `QuestionRotationTests.cs`.
- What: 3.2, generator side.
- **Done when:** tests cover `recipe` written and null, the new image paths with `?v=`, a missing extra image (null plus one warning), that two craft questions with different recipes are two identities in one hour, the fixed last answer, and old hour files unchanged byte for byte for existing categories (export the same 3 hours before and after on the same DB and compare).

### T44 — Show recipes in the game and the archive (ticket-sonnet, model: Sonnet, effort medium)
- Branch `rework/T44`. Depends on: the contract in 3.2 only (runs in wave 1). It needs B1 settled first.
- Files: `web/public/app.js`, `web/public/game.html`, `web/public/app.css`, `web/src/archive.ts`, `web/test/round-logic.test.ts`, `web/test/archive.test.ts`.
- What: render `recipe` (tiles, "×n" badge, "tool" tag, wraps on phones, reserved height so nothing jumps) and prefetch its images like the answers. An answer without an image next to answers with one keeps the layout. Hours without `recipe` look exactly as today.
- **Done when:** `npm test` passes, with tests for a recipe of 1 and of 7 entries, no recipe, and the archive markup. On `wrangler dev`, with a hand-made hour file holding a 7-entry recipe and a "This is not a valid craft" answer, it looks right at 360 px and 1920 px (screenshots in the report).

### T45 — Five new categories, switched off (ticket-haiku, model: Haiku, effort low)
- Branch `rework/T45`. Depends on: nothing.
- Files: `Questions/QuestionWeights.cs` (keys `hideout`, `crafts`, `barters`, `trader-levels`, `item-names`; the families from 3.3), `Questions/QuestionSources.cs`, five stub files in `Questions/Sources/` (`CreateGroups => []`), `appsettings.json` (the five at weight 0), `TestCatalog.PlanWeights`.
- **Done when:** build and tests pass, the cycle is still 34, and `sample --category hideout --Questions:Weights:hideout=1` runs without a crash (no question is fine).

### T46 — Clean item pictures (ticket-sonnet, model: Sonnet, effort medium)
- Branch `rework/T46`. Depends on: T42.
- Files: new `Services/ExtraImageSync.cs`, `Services/CatalogSyncJob.cs`, `Program.cs` (part of `images`), a shared type allow-list `Questions/ItemNameTypes.cs` (T53 reuses it), tests.
- What: download `image512pxLink` for every active item of the allowed types in 3.5 (presets: the default preset's 512 image) as `App_Data/images/{pageId}-clean.webp`, (no boss portraits). Same rules as the tile images: download only what changed, keep the old file on failure, retry at the next sync.
- **Done when:** tests cover a changed URL, a failed download and the allow-list. A real `images` run reports the number of files and the MB (expected about 500–900 clean pictures).

### T47 — Hideout build questions (ticket-sonnet, model: Sonnet, effort medium)
- Branch `rework/T47`. Depends on: T42, T45. Files: `Questions/Sources/HideoutSource.cs`, `tests/…/HideoutQuestionTests.cs`.
- What: the three `hideout` kinds in 3.3, in one group. Use station names from `hideout_en` and write "the Medstation level 2".
- **Done when:** tests cover each kind, money formatting, the requirement kind's mixed answers, the number-in-name skip and a single right answer. 10 samples with `--Questions:Weights:hideout=1` are checked against the raw feed by the agent.

### T48 — Trader loyalty requirement questions (ticket-sonnet, model: Sonnet, effort low)
- Branch `rework/T48`. Depends on: T42, T45. Files: `Questions/Sources/TraderLevelSource.cs`, `tests/…/TraderLevelQuestionTests.cs`.
- What: the two `trader-levels` kinds. Exclusions as in section 2. No money kind (B3).
- **Done when:** tests cover both kinds, the excluded traders, decimals and answers that are all different; 10 samples are checked against the feed.

### T49 — Craft questions: ingredient, count, time (ticket-sonnet, model: Sonnet, effort medium)
- Branch `rework/T49`. Depends on: T43, T45. Files: `Questions/Sources/CraftSource.cs`, `tests/…/CraftQuestionTests.cs`.
- What: kinds `ingredient`, `ingredient-count`, `craft-time` (3.3). Groups are the stations with at least 15 usable crafts (Workbench, Lavatory, Medstation, Nutrition Unit, Intelligence Center), rotated equally.
- **Done when:** tests cover each kind, tools left out, products with two recipes, the leak rule, and the 5% gap; 10 samples are checked against the feed.

### T50 — "What do these components craft into?" with invalid crafts (ticket-opus, model: Opus, effort high)
- Branch `rework/T50`. Depends on: T49. Files: `Questions/Sources/InvalidCrafts.cs` (new), `Questions/Sources/CraftSource.cs` (adds the `craft-into` kind), `tests/…/InvalidCraftTests.cs`.
- What: 3.4 exactly.
- **Done when:** tests cover each mutation, the "never equal to any craft at any station" check over **every** invalid recipe made from the full fixture feed (all subjects × 50 seeds), the retry and fallback, the 1-in-4 share over 1,000 turns (±5%), answer 4 always "This is not a valid craft", and the reveal texts ≤60 characters. The report includes 5 valid and 5 invalid samples.

### T51 — Barter questions (ticket-sonnet, model: Sonnet, effort high)
- Branch `rework/T51`. Depends on: T43, T45. Files: `Questions/Sources/BarterSource.cs`, `tests/…/BarterQuestionTests.cs`.
- What: kinds `barter-gives` and `barter-costs` (3.3). Groups are the 7 traders, rotated equally (so Mechanic does not take over).
- **Done when:** tests cover duplicates, an ambiguous input set, two recipes for one item, a changed count that turns out real (refused), dogtags, presets and the leak rule; 10 samples are checked against the feed.

### T52 — REMOVED (Gil: no boss questions)

### T53 — "Name this item" (ticket-opus, model: Opus, effort high)
- Branch `rework/T53`. Depends on: T43, T46. Files: `Questions/Sources/ItemNameSource.cs`, `Questions/ItemNameCandidates.cs`, `src/TenThousandHours.Generator/item-names.json` (the 43 entries and the deny list from 3.5), `Program.cs` (`name-candidates`), `tests/…/ItemNameQuestionTests.cs`.
- What: 3.5 exactly. Curated entries win over the automatic ones. A curated name that matches no item is a warning; a malformed file stops every command.
- **Done when:** tests cover the type and pattern exclusions, variants and shared short names, the look-alike finder, every misspelling rule, "a wrong spelling is never a real name" (over the whole sample catalog), the curated override, the fill-up with misspellings and the clean image. The report gives the pool size (target ≥150) and 15 samples (5 look-alike, 5 misspelling, 5 automatic).

### T54 — New weights (ticket-haiku, model: Haiku, effort low)
- Branch `rework/T54`. Depends on: T47–T53 merged. Files: `appsettings.json`, `TestCatalog.PlanWeights`, `tests/…/QuestionScheduleTests.cs` (cycle 48).
- What: the table in section 4 (as revised: sum 48).
- **Done when:** the existing spread tests pass with the new families (≥5 within a category, ≥2 within a family, across the cycle boundary too), and `stats` on a 24 h export is within ±1 per hour of the table.

### T55 — Document the new categories (ticket-haiku, model: Haiku, effort low; retry on Sonnet)
- Branch `rework/T55`. Depends on: T54. Files: `docs/catalog-data.md` only.
- What: add the five rows to the "What is asked" table, a section each (with the invalid-craft rules, `item-names.json`, the clean pictures, `FeedRecords`/`ExtraImages`, `gamedata`/`name-candidates`), and the new weights. Read the merged code, not this plan, where they differ.
- **Done when:** every statement matches the code (the agent lists any it could not check).

### T57 — "Questions Weights" page (ticket-sonnet, model: Sonnet, effort medium)
- Branch `rework/T57`. Depends on: T54 (the final weights; T44 merged so the footers are settled).
- Files: new `web/public/weights.html`, `web/public/app.css`, the footer of every page (`index.html`, `game.html`, `how-to-play.html`, `about.html`, `faq.html`, `privacy.html`, the footer in `web/src/archive.ts`), `web/src/site.ts` / `sitemap.ts` (route and sitemap entry, the same way `/about` is served), `web/test/*.test.ts`.
- What: a static page "Questions Weights" with a table: category, what it asks (one short line), weight, share of rounds (%), average rounds per hour. A footer link "Questions Weights" (`/weights`) is added at the bottom of every page, after "Privacy". Same page layout as the text pages (AdSense meta tag, footer links, no PayPal script).
- Must not drift: a test reads `src/TenThousandHours.Generator/appsettings.json` (`Questions:Weights`) and fails when the table's categories or weights differ from it, and when the shares don't add up to 100%.
- **Done when:** `npm test` passes; the page and the footer link are checked on `wrangler dev` at 360 px and 1920 px (screenshots in the report). Categories at weight 0 are shown as "off" or left out (say which).


### T56 — Final verification (ticket-opus, model: Opus, effort high; read-only except the progress note)
- Branch: none (works on `main` after the merges). Depends on: T42–T57 (no T52).
- Steps: build, `dotnet test`, `npm test`. Run `sync` on the real DB, then `export` 24 h into a scratch folder, then `stats`.
- Check, for every new category, 10 samples against the raw feed: no leaks, one right answer, and no "LL"/"loyalty level" text outside `hideout` build-requirement and `trader-levels`. Every invalid craft in the export must be absent from the raw crafts feed, and the invalid share must be ≈25%. Recipe hours must render on `wrangler dev` (phone and desktop). Old categories must be unchanged apart from their share.
- Produce the review list for Gil: the `name-candidates` output.
- **Done when:** a ≤15-line report ranked by severity. The coordinator fixes high-severity findings as small Sonnet tickets before release.

**Release (coordinator, after T56; see B7):** deploy web first (T44), check it live, then merge the generator. Optionally replace the hours that haven't started yet by hand (B8). Record everything in `rework-progress.md`.

## 6. BLOCKERS FOR GIL

**ANSWERED 2026-12-15:** defaults accepted for 1, 2, 5, 6, 7, 8, 11, 12. B3: no money; ask both reputation and player level. B4: no boss questions at all. B9: weights as in section 4 (sum 48) plus the weights page T57. B10: misspellings, similar real items and real-brand traps all welcome. Original wording below for the record.

1. **Uncommitted work on `main`.** Default:
   - Your web edits (site banner, "Choose a game" link moved to the bottom, footer without "How to play" on `/game`, the test change): the coordinator runs `npm test` and commits them on `main` as your change before wave 1 starts. T44 edits the same files.
   - The blank line in `CatalogDbContext.cs`: left alone. Before merging T42, the coordinator stashes that one file and restores it afterwards.
   - The untracked `AGENTS.md` (a Codex copy of CLAUDE.md): never committed, never touched.
2. **The "never show a trader's loyalty level" rule.** Default: it stays for price and barter questions. It does **not** apply to the hideout trader requirement and the new `trader-levels` questions, which are about the level itself.
3. **Money requirement for trader levels** no longer exists (feed and wiki). Default: drop it and ask the required **player level** instead.
4. **Boss followers.** Only 5 followers have names (Big Pipe, Birdeye, Basmach, Gus, Vengeful Killa). Default: ask those with look-alike spellings, and add "Which of these maps can [boss] spawn on?" to fill the category. If you meant the random guard nicknames, send a list for `bosses.json`.
5. **Yes/no question.** Default: "Is X an ingredient…" becomes "Which of these do you need to craft this at the [Station]?" with 4 items. The site needs exactly 4 answers.
6. **Wording.** Default: the texts in table 3.3: "the Medstation level 2", "loyalty level 3 with Prapor", the station named in "What do these components craft into at the Workbench?", and (no boss wording: bosses were dropped).
7. **Contract and web change** (`recipe`, clean pictures). Default: ticket agents may change the data contract, `web/public` and `web/src`. The coordinator may merge and deploy the web part first, under the T32–T40 rules (only when green, live check, revert if broken).
8. **Replacing published hours by hand** after release, so the new questions show at once. Default: yes, only hours that haven't started.
9. **Weights.** Default: the table in section 4 (sum 48, money 3 → 2, the rest unchanged).
10. **"Name this item" list.** Default: ship the 43 entries in 3.5, including the RK foregrips and the real-brand traps (Zippo, Marlboro, Rolex, Winston, Cricket, Jamaica). You review the `name-candidates` output from T56 and strike lines; that never blocks the merge.
11. **Invalid crafts.** Default: 1 in 4 rounds, with "This is not a valid craft" always the 4th answer.
12. **Parallel agents in git worktrees** (no shared working tree). Default: yes.

No new secrets are needed. The only network use is public GETs to `json.tarkov.dev` and `assets.tarkov.dev` (sync), and later the usual "Rounds" workflow.
