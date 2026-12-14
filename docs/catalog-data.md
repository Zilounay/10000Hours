# Game catalog storage and updates

## Storage

SQLite lives at `src/TenThousandHours.Generator/App_Data/10000Hours.db` by default (override with `Catalog:DatabasePath`). Item images are downloaded under `App_Data/images` (next to the database) as `{pageId}.{ext}`; the database stores each item's source image URL, where it came from (`ImageSource`) and a relative storage key, not the image bytes. See "Item images" below.

- `WikiSourcePages` uses the MediaWiki page ID as its stable key and tracks the imported revision, latest pending revision, and content hash.
- `CatalogItems` stores an item's name, item category, Tarkov game-item ID, image references, and requirements. The game-item ID links Wiki pages to the price feed without fuzzy name matching.
- `StatCategories` defines canonical statistic keys, display names, value kinds, units, aliases, and comparison mode. Adding an unfamiliar stat means adding a category row, not changing the database schema.
- `ItemStats` stores each item/stat value separately. Numeric values use canonical units. Comparisons use the same `StatCategoryKey` and normalized `ContextKey`; `ContextJson` keeps the qualifiers (for example, trader and loyalty level for a price). `OriginalValue` preserves the wiki's source text.
- `QuestRecords` stores quest requirements, objectives, and rewards as JSON arrays so new kinds can be represented without schema migrations.
- `WikiSkippedPages` records pages the importer looked at and left out: page ID, title, the wiki revision judged, the reason (`no-infobox`, `quest-infobox`, `not-quest-page`, `key`, `map`), the rule version and the time. See "Skipped pages".
- `WikiSyncStates` stores the change-feed checkpoint.

Examples of stat keys are `weight`, `recoil`, `damage`, `penetration`, `bullet_velocity`, `healing`, `vendor_price`, and `trader_buy_price`. Trader offers retain their source currency, direction, trader, and (for purchases) loyalty level in their unit and context, so only comparable offers are grouped together.

Requirements, objectives, and rewards are arrays of typed objects. For example, a requirement can be `{ "kind": "trader-level", "target": "Skier", "value": 4, "sourceText": "Skier LL4" }`, and an item reward can be `{ "kind": "item", "itemPageId": 1234, "quantity": 1 }`. Each object keeps a stable `kind` key and structured values; unknown fields and source wording can be retained as JSON for later mapping. Quest rewards that point to an item should reference that item's MediaWiki page ID.

## Initial Tarkov Wiki import

From the `src/TenThousandHours.Generator` folder, run:

```powershell
dotnet run -- import
```

This command discovers item categories (including nested subcategories), weapons, ammunition, weapon mods, gear, medical supplies, food, armor, and quests through the Tarkov Wiki MediaWiki API. It imports page IDs, revisions, source URLs, infobox statistics and requirements, and quest descriptions/objectives/rewards. Item images are chosen and downloaded by the image step that follows (below). It exits when the import completes. Run `dotnet run -- sync` to refresh an existing catalog (it runs the import instead when the database is empty). Importing again refreshes the discovered pages and is safe to repeat.

The importer retains each page's revision ID, source URL, and original statistic text. Values that cannot be parsed as a single number remain text rather than being guessed. Numeric values are normalized for recognized units such as item weight. Images retain their source URL and are stored separately from SQLite. Verify the wiki's current content and image license before redistributing imported data or assets.

## Questions

| Command | Purpose |
|---|---|
| `dotnet run -- export --out <dir>` | Writes the hour files the game reads (format: "Data contracts" in [rework-plan.md](rework-plan.md)) and copies the images they use to `images/{pageId}.{ext}` |
| `dotnet run -- sample [count] [--category <key>]` | Prints questions for checking, from the round running now |
| `dotnet run -- quests` | Refreshes the quests from the feed only (`sync` and `import` do it too) |
| `dotnet run -- popularity` | Judges again how well known every item is (`sync` and `import` do it too; see "How well known an item is"). Run it after changing `popularity-overrides.json` |
| `dotnet run -- stats <dir>` | Counts the questions per category in an exported folder |

### Which category is asked when

Each category has a weight in `appsettings.json` (`Questions:Weights`; 0 turns it off). One cycle holds each category exactly that many times, spread out, and then repeats: `slot = round % (sum of weights)`. A category without a question source is left out and logged. An unknown category, a negative weight or a sum of 0 stops every command. To try a category that is off: `sample --category parts-other --Questions:Weights:parts-other=1`.

Everything follows from the round number, the catalog and the weights. The cycle gives each category a running counter. That counter rotates the category's groups (for example foregrips, pistol grips, stocks, muzzle devices), then the kinds in a group (ergonomics or recoil, value or comparison), and walks each kind's pool in a fixed shuffled order, so an item is not the subject again before the rest of the pool (known and obscure items are walked separately, see "Well-known items first"). An hour is always worked out from its first round, so no question comes twice in an hour: the same text with the same item, or for a comparison the same text with the same four answers. If a category has nothing to ask, another one fills in; `"question": null` is written only when all of them fail.

### What is asked

Items are grouped by the wiki's `type` stat, never by name, and only items of one type are compared. Items without a type (ammo packs) are not used. Only the stats listed in a source are asked, so an unknown wiki field never becomes a question.

| Category | Questions |
|---|---|
| `ammo` | Damage (per pellet for buckshot) and penetration of rounds, slugs and buckshot |
| `ammo-other` | Bullet velocity, armor damage, heavy and light bleed chance, fragmentation chance |
| `parts` | Ergonomics and recoil of foregrips, pistol grips, stocks and chassis, muzzle devices (flash hiders and muzzle brakes, suppressors, muzzle adapters). Parts with a recoil of 0 are left out of the recoil questions |
| `parts-other` | Ergonomics and recoil of the other parts, heat, magazine capacity and load speed, refresh rate, zeroing. Off |
| `armor` | Armor class (for vests and armored rigs: of the default plates), durability, ricochet chance of helmets |
| `weapons` | Ergonomics, rate of fire (automatic guns only), effective range |
| `caliber` | Caliber of weapons and magazines (see "Caliber questions") |
| `slots` | Slots inside backpacks, chest rigs, armored chest rigs, cases and secure containers (see "Slot questions") |
| `supplies` | Meds, food and grenades, in six groups (see "Supplies questions") |
| `weight`, `loot-xp` | Any item type |
| `trader-buys` | What a trader pays you, one group per trader, asked only about the trader who pays most for the item (see "Best buyer") |
| `trader-sells` | What a trader charges you, one group per trader |
| `quests` | Quests that are in the game now, in six kinds (see "Quest questions") |

A type with fewer than 3 different values of a stat gives no value question, and with fewer than 4 no comparison. Never asked: the recoil of ammunition, accuracy, and items whose name shows the value ("30-round magazine" for a capacity of 30).

### Well-known items first

Every item has a tier, **known**, **familiar** or **obscure** (see "How well known an item is").

- **Four items as answers:** at least 2 known, at most 1 obscure, never two colour variants of one item (`ItemVariants`). `AnswerPicker` fills the open places; when a pool cannot give this, it relaxes one step at a time: (known at least, obscure at most) 2/1, 1/1, 0/1, 1/2, 0/2, 0/3, 0/4. Only the colour variants are never relaxed. In a comparison the values stay at least 5% apart if possible, and the other three items are the nearest in value that give the wanted mix. A pool with fewer than 3 items that are not obscure (the pistol slides of one trader) is left out when the same kind has a better pool.
- **One item as the subject:** obscure in 1 of 15 turns (`PoolWalk`). A kind's pool is split into the obscure items and the rest. Each part is walked in its own fixed order, so neither repeats an item before the rest of its part was asked. With fewer than 14 recognizable items the obscure ones take the extra turns, so three known items are not asked all day. A pool where the obscure items are a small share anyway is walked as one.
- An item without a tier (a database that was never judged) counts as familiar.

`export` logs the share of questions with four items that show at least 2 known ones, and how many have four obscure ones (it should be 0).

### Caliber questions

The table of calibers is in one place, `Questions/CaliberFamilies.cs`: five families (pistol and SMG, assault rifle, large rifle, shotgun, launcher), each in order of bullet size, with the aliases of every caliber ("12ga", "9x18PM", ".338 LM", "40mm"...). The right answer is the first caliber of the item, written as in the table. The three wrong answers are picked from the five calibers of the same family that are nearest in the list (the larger one first on a tie), after taking out the other calibers the item accepts ("5.56x45mm NATO, .300 Blackout"). The family follows from the caliber, not from the weapon type, and answers never come from another family. `16/70` is in the shotgun family only as a wrong answer. Calibers are compared regardless of spelling (spaces, "mm", upper case, aliases); an alias that two calibers share ("40mm") is not guessed. A caliber that is not in the table (the toy gun's `20x1mm`, or one new in the game) is never asked or offered and is logged once per run.

The name above the picture has the caliber and all its aliases taken out. An item is left out of the pool when an alias is part of a longer word in its name ("AK-308", "NL545"), when the removal leaves a broken name, when its tile short name shows the caliber ("PMAG 7.62", "UMP 45"), or when the family cannot supply 3 wrong answers.

The tile short name is `CatalogItems.FeedShortName`, filled by the image sync from the feed item that matched the item (`ItemImageSync`). The items feed only holds the translation key ("{id} ShortName"), so the sync also reads `regular/items_en` (about 2 MB). The wiki `ShortName` is not used for this: the wiki has none for any weapon or magazine. Until the next sync fills it, no item is skipped for its short name.

### Wording

A question names the item type ("What is the ergonomics of this foregrip?"). Questions about one item do not name it: the hour file's `itemName` holds the name, which the game shows above the picture (`null` for comparisons; hours published before this change have no `itemName`). Recoil is worded as a reduction ("Which stock reduces recoil the most?"), because the stored values are negative.

Trader questions never show the loyalty level: all levels of a trader (per currency) form one pool, and an item that the trader has at two different prices is left out of it. Texts: "How much does this cost from Mechanic?", "How much can you sell this to Mechanic for?", "What's the most expensive/cheapest item from Mechanic?", "What's the most expensive/cheapest item to sell to Mechanic?".

### Best buyer (`trader-buys`)

For each item the trader is the one with the highest offer **in roubles**, after removing Ref, Fence, Prapor and Skier (`TraderSource.BestBuyers`). The rouble value is the feed's own `priceRUB` (the game's rate, about 123 per dollar, but it varies per offer), stored by the price sync as `priceRub` in the offer's `ContextJson` next to the price. The rate is never hard-coded and never Peacekeeper's 168 for buying a dollar. The question shows the price in the currency the trader pays. A rouble offer is its own rouble value.

- An item is left out when two traders offer the same best amount (no single best trader).
- An item is left out when any of its offers is a foreign-currency offer without a rouble value: that is a row stored before this existed (the CI database starts there; `sync` runs before `export`, so the first sync fills it). No rate is guessed.
- A trader gets a group only with at least 30 items (`TraderSource.MinBestBuyerPool`), and the comparison kind only with at least 30 items in types that have 4 different prices. Otherwise an equal share of the rounds would repeat the same few questions all day. In the real catalog Mechanic, Therapist, Jaeger and Ragman qualify; Peacekeeper is the best buyer of one or a few items and has no group (he stays in `trader-sells`).
- A comparison shows four items with the same best trader and the same type.

### Slot questions

The value is the feed's `capacity_slots` when the item has one, else the wiki text, in its three formats: `4x5 grid (20 slots)` (also `5x6 (30 slots)`) and `35 slots 1x 5x5 grid ...` in the `slots` field, `Provides 64 inventory slots while only taking up 16` in the `effect` of cases (`SlotCapacity`). This is decided when asking. The groups (backpacks, with the wiki's "Bag" type; chest rigs; armored chest rigs; cases, the wiki's "Container" type; secure containers) are never mixed. A group needs at least 15 different items (`SlotsSource.MinGroupPool`) or it gets no turns of its own, so the equal rotation does not repeat the same few questions; the 9 secure containers get a quarter of the turns of the cases. Colour variants are one item (`ItemVariants.GetVariantKey`: the name without a trailing colour bracket; same key and same value is one item, and two variants never share a question). An item is skipped when its name or short name shows the number. Wrong answers are slot counts that other items of the group have.

### Quest questions

The source is Tarkov.dev's `regular/tasks` (with `tasks_en`, `maps_en` and `traders_en` for the English texts), never the wiki's quest pages: the wiki also lists old events and renamed quests. `TarkovQuestSyncClient` stores them in `FeedQuests` (one row per task; objectives, requirements and rewards as JSON) in one transaction, after the prices in `sync` and `import`, or alone with `dotnet run -- quests`. A failed or empty download is only a warning in a sync (the stored quests stay, prices and images still sync); the `quests` command fails. A reward is matched to the catalog with `FeedItemMatcher`; money (the feed's money category) is dropped, and everything that touches a reward in any form is stored as "related": start and failure items, unlocked offers, the parts of a preset (so its base weapon) and the rounds of an ammo box.

Ref's quests (Arena) and the `[PVP ZONE]` quests are left out. Quests with one name are one quest (the BEAR and USEC versions). Six kinds, rotated equally (`Questions/Sources/QuestSource.cs`):

| Kind | Text | Pool |
|---|---|---|
| trader | Which trader gives the quest "X"? | quests of one trader only, whose name shows no trader (the name as words, or a word that starts like one: "Therapy") |
| objective-to-quest | Which quest has the objective "..."? | objectives that belong to one quest only |
| quest-to-objective | What do you have to do in the quest "X"? | the same objectives; wrong ones are objectives of other quests, of the same type and about the same length |
| map | On which map is the quest "X"? | quests whose objectives and own map are on exactly one map (Ground Zero 21+, Night Factory and the dark Lab count as their base map) |
| unlock | Which quest do you unlock by finishing "X"? | quests that need nothing but X, finished |
| reward | Which of these is a reward for the quest "X"? | items every version of the quest gives when finished |

An objective is asked when it is not optional, has a type that says what to do (not "Hand over the items", loyalty levels, skills or "Complete the task"), has 14 to 90 characters, and (hand-overs and searches) names the item. Wrong answers: other traders; other maps (at least 3 quests have it as their one map); quests of the same trader when there are enough, with names of about the same length; items of the same type that are no reward of the quest in any form, no bracket variant of one, and preferably rewards of other quests. Nothing leaks: a quest name may not be in an answer, an objective, a reward name or a map name as whole words; a series (the name before " - ", also "Gunsmith" and "Gunsmith Master") never meets itself in the question and the answers, and the four answers are four different series. For "unlock", every quest that needs X in any way, and everything that needs or follows them, is kept out of the wrong answers. Quest names stay in the question; `itemName` is null.

### Supplies questions

Six groups take equal turns (the six medkits get as many questions as the 45 foods and drinks), then the kinds inside a group. Only items of one group are compared, and the wrong answers of a number come from the same group first (`OnlyExistingValues`: real values of the group, never a made-up step, where the group has four or more different values). Nouns: "this medkit", "this bandage" (splint, tourniquet, applicator, surgical kit), "this painkiller", "this injector", "this food" / "this drink", "this grenade".

| Group | Items | Kinds |
|---|---|---|
| medkits | 6 | total HP, max heal per use, HP cost to stop a light and a heavy bleed (value and highest/lowest), "Which medkit can NOT stop a heavy bleed?" (four stop it and two do not, so "which can" has no single right answer) |
| bandages and surgical kits | 10 (type "Injury treatment") | uses (surgical kits too), use time (not the surgical kits: 16 and 20 s), "What does this X treat?" (what it cures; a splint is not asked, its name says fractures) |
| painkillers | 5 (pills and balms in one pool) | uses, use time, energy and hydration change (signed: "+5", "-19", "0"), "Which painkiller also treats contusion?" |
| injectors | 22 with a feed list | "Which injector boosts your Endurance skill?" (the other three have nothing of that kind), "What does this injector do?" (a benefit; the wrong answers are benefits of other injectors that this one does not have), "What is a downside of this injector?" |
| food and drink | 26 food, 19 drinks | energy, hydration change, use time (food and drink are never compared with each other) |
| grenades | 13 | fuze time, contusion radius, fragments, explosion radius (maximum distance of the feed); all kinds in one pool |

**Injector effects** (`StimEffects`): the feed lists `cures` and `stimEffects`. They are merged to one effect per family and direction (an effect that appears twice is shown once; the `Removeallbloodlosses` effect and the bleed cures are one "Stops light and heavy bleeds"), read as short plain text with value and duration ("Endurance +20 for 3 min"), and split into benefits and side effects by sign (cooling is a benefit, a rise in body temperature a side effect). A wrong answer never has the family of the right one in any form, whatever its sign. Injectors with chance-based effects (the Obdolbos cocktails) are never asked and never offered. Effects the game has no English text for (hidden or technical ones) count for the check but are never shown. Injectors without any effect in the feed (Morphine) are not asked about. The tile's short name is the name above the picture ("Zagustin", not "hemostatic drug injector").

**Left out, with the reason (checked against the wiki text):** the painkiller duration (the wiki says 95, 155, 290, 350 and 370 s where the feed says 80, 150, 280, 300 and 350); the limb health after surgery (two surgical kits, and the wiki has no values); the fuze time of the RDG-2B smoke grenade (wiki 3 s, feed 3.5 s) and of "F-1 hand grenade (Reduced delay)" (its name says it); the energy and hydration of "Bottle of YMXC water" (the wiki has the two numbers swapped); the energy-rate value of the SJ1 injector (feed -0.25, wiki -0.2/s; it counts as an effect but is not shown). The values the feed and the wiki agree on were kept. The number of uses has no wiki value to check; it comes from the game files.

### Code

`Questions/Sources` has one class per category. It returns groups of kinds, and a kind is a pool of subjects plus a function that makes a question about one of them. To add a category, add a source and list it in `QuestionSources`. Shared code: `QuestionSchedule` (the cycle), `QuestionRotation` (counter to group, kind and subject), `StatQuestions` (value questions and comparisons from a `StatRule`), `QuestionAnswers` (wrong answers, shuffling), `AnswerPicker` and `PoolWalk` (well-known items first), `ItemTypes` (type lists and how a question names a type), `QuestionCatalog` (the loaded data).

## Source and update flow

The source is the Tarkov Wiki's MediaWiki API. The initial import creates one `WikiSourcePages` row for each successfully parsed item or quest page, recording its page ID, revision ID, timestamp, and canonical URL.

## Skipped pages

`PageSkipRules` (one class) decides whether a wiki page is left out of the catalog; the reasons are in `SkipReasons`. The importer records every skipped page in `WikiSkippedPages` with the revision it judged, so a sync does not fetch it again. A skipped page is offered to the importer again only when:

- its wiki revision changes (the change monitor removes the record when it sees a newer edit),
- its title changes (a rename shows in the category listing), or
- `PageSkipRules.Version` is higher than the version stored in the record. Anyone who adds or changes a rule increases `Version`; the next sync then judges every older record again (one fetch of those pages) and renews or removes it.

**Keys and maps (T18)** are valid items that are left out on purpose, with the reasons `key` and `map`. The rule is in `PageSkipRules`: a page that uses `Infobox key` (keycards included), or an item title with the whole word key, keys, keycard or keycards, is a key; a title with the whole word map or maps is a map. `PageSkipRules.NameExceptions` lists the four that stay (Key tool, Key case, Keycard holder case, RFID keycard encryption device). A quest is never judged by this rule. The list of never-used item types is next to it (see "Never-used types" below). These two reasons are judged again on the **stored** items at every sync, without downloading pages: the catalog keeps only the title, so the sync asks the wiki which pages use `Infobox key` (one listing request) and applies the rules to every tracked item. A stored item the rules exclude gets a record and becomes inactive; a record whose page no longer matches is removed and the item is active again. So a rule change takes effect on the next sync, and a database made by older code needs nothing else. If the listing request fails the sync stops and changes nothing. Published hours are not replaced, so a key or map can still appear in questions for up to 24 hours after the first run.

A successful import of the page removes its record. A page the wiki no longer lists loses its record. A failed request (HTTP error, timeout) records nothing, and neither does a page the wiki returns no content for, so those are retried. A skipped page that already has a catalog item (it lost its infobox, or a rule such as keys and maps now excludes it) becomes inactive, and `SyncActiveFlagsAsync` does not reactivate it while the record exists.

**Never-used types (T25)** are valid items that no question may show, as subject or as answer: quest items, notes, audio tapes, posters, weapon camouflage, armbands, vanity helmet mods, extraction intel, BattlePass documents and every kind of loot container (`PageSkipRules.NeverUsedTypes` and the ending "loot container"; the types Container and Secure container stay). They are not skipped pages: `QuestionCatalog` filters them when it loads, and every question source, trader offer and quest reward goes through it. The type is a stored stat that a wiki edit can change, so this needs no new rule version, no download and no records, and it works at once on an older database.

## How well known an item is

`PopularitySync` runs in `sync` and `import`, after the quests, and as the command `popularity`. It stores `PopularityScore` and `PopularityTier` on `CatalogItems`. Questions read only the stored tier, so they follow from the catalog alone.

- **Sources:** `items`, `tasks`, `barters`, `crafts` and `hideout` from Tarkov.dev. Items are matched like images and prices (game ID, then page title). `FeedUsage` counts the uses: a preset counts for its weapon, an ammo box for its rounds, and an objective that accepts any of n items counts 1/n for each.
- **Score:** log2(1 + flea offers) + 1.2 * log2(1 + quests, barters, crafts and hideout levels) + log2(1 + weapon presets) + 0.5 when a trader sells it. An item that is never on the flea market but is used or sold gets the middle number of offers of its group.
- **Tier:** items are ranked within a group of types, and each group has its own shares (`PopularityRanking.Groups`): 65% of the assault rifles are known, 10% of the mounts. A type that is not in the table is its own group with 25% known and 40% familiar. Colour variants share one place and one tier. Equal scores stay together. A score of 0 is always obscure.
- **Margin:** a stored tier changes only when the score is 0.6 past the border (about 50% more offers, or a third fewer), so daily changes on the flea market do not move items. The first run has no stored tiers and uses the plain borders.
- **Failures:** if a feed fails or is empty, or fewer than 30% of the items have flea offers (as after a wipe), the stored tiers stay and the sync only logs a warning.

**Corrections** go into `src/TenThousandHours.Generator/popularity-overrides.json` and always win:

```json
{
  "items": { "FN SCAR-L 5.56x45 assault rifle": "known" },
  "patterns": { "*polymer foregrip*": "obscure" }
}
```

The tiers are `known`, `familiar` and `obscure`. `items` holds page titles; a title also counts for the other colour variants, unless they have their own line. In `patterns`, `*` stands for any text; the first pattern that fits wins, after the titles. Capitals do not matter. A mistake in the file stops every command, and a line that fits no item is logged as a warning.

## Item images

Every item shows the icon it has in the game. The first source that exists wins, and the database keeps which one in `CatalogItems.ImageSource`:

| `ImageSource` | What | Where from |
|---|---|---|
| `tile` | The inventory tile: coloured background and short name | Tarkov.dev `gridImageLink` of the matching feed item |
| `preset-tile` | The same for weapons: the tile of `properties.defaultPreset`, which shows the weapon with its default parts | Tarkov.dev |
| `icon` | The inventory icon from the wiki. Weapons have no `icon` field; their icon is a nameless parameter of the infobox (`\|Glock17 icon.png     (Icon is hidden on purpose, ...)`) | The infobox, then `prop=imageinfo` for the URL |
| `image` | The 3D render | The infobox `image` field |
| none | No image. The wiki's automatic `pageimages` guess is never used (it gave reticle pictures for scopes and unrelated pictures for 580 items) | |

The file name (`ImageStorageKey`) follows the real type of the download, so it can change from one sync to the next (`images/123.png` to `images/123.webp`). The old local file of that page is deleted only after the new one is saved and stored in the database. Hours that are already published keep pointing at the old names in R2; nothing is ever deleted there.

A new picture often has the same name as the old one. Cloudflare and browsers keep images for 24 hours, so `export` writes the address with a content hash (`images/123.webp?v=1f0c9a3e`). Without it players saw the old wiki pictures for a day after T17.

**Matching with the feed.** `FeedItemMatcher` (one class, also used for the prices, and by every question source that needs the feed item of a catalog item or the other way round) matches on the game item ID first (a page that covers several variants lists several IDs; the first one in the feed wins), then on the page title taken from `wikiLink` (URL-decoded, underscores to spaces). A title that several feed items share is skipped as ambiguous. Weapon presets are separate feed entries that share the weapon's wiki page; they are never matched, so prices come from the base item. When two catalog items want one feed item, the match is one to one: the item whose title is also the feed's title wins, then an active item, then the lowest page ID.

**Refresh.** `sync` (and `import`, and the `images` command alone) compares the wanted source of every active item with the stored one and downloads only what differs or is missing. A second sync with nothing new downloads nothing and asks the wiki nothing. For items without a tile the infobox file names are stored (`WikiIconFile`, `WikiImageFile`, read at `ImageFilesRevisionId`); a database from before this change has them filled in once by reading those pages (50 per request), and a changed wiki page refreshes them through the normal import. A failed download keeps the old file and URL, and the next sync retries it. An unavailable or empty feed changes nothing, and an item that has a tile never falls back to the wiki. When the feed lists a tile but its link is dead, an item without a picture (or with only the old wiki guess) uses its wiki icon or 3D render, and every sync tries the tile again. Items with only a 3D render stay in the questions (decided by Gil, 2026-12-14).

**Switching to the plain drawing.** Tarkov.dev has the same drawing without the background and short name: `image512pxLink` (`https://assets.tarkov.dev/{id}-512.webp`, about 20-110 KB) and `image8xLink` (`-8x.webp`, up to about 640 KB). They are not used now. The tile URL is chosen in one place (`ItemImageSync.WantedFor`, with a comment); change it there.

**Display.** A tile is 64 px per inventory cell (1x1 up to about 6x2 or more). `app.css` gives the picture slots a fixed size (no jump while loading), keeps the proportions and shows a picture at twice its natural size at most (`app.js` sets the width after the load), smaller where the slot is too small.

## Prices

Trader offers come from Tarkov.dev's public JSON data: [`regular/items`](https://json.tarkov.dev/regular/items) provides `sellToTrader` offers (what a trader pays the player) and `buyFromTrader` offers (what the player pays a trader), while [`regular/traders_en`](https://json.tarkov.dev/regular/traders_en) maps trader IDs to English names. Prices are matched with `FeedItemMatcher` (wiki infobox `node` ID and Tarkov.dev item ID, then the page title; see "Item images"). The source currency is retained (for example, Peacekeeper prices are shown in USD); converted RUB values are used only when the source currency amount is unavailable. Purchase offers retain their minimum trader level. What Ref pays is never asked. Each successful sync replaces the stored trader-offer rows as one database transaction; an unavailable or malformed feed does not erase the previous prices. The initial Wiki import and daily update both refresh prices. To refresh prices without re-importing the Wiki, run:

```powershell
dotnet run -- prices
```

Run the Wiki import once after updating to populate game-item IDs before using the price-only command.

The `Rounds` GitHub workflow runs `sync` and then `export` twice a day. `sync` queries the global Recent Changes API from the last successful scan (with a small overlap), follows API continuation tokens, and compares changed page IDs with tracked source pages. Changed pages are fetched and re-parsed, a category scan discovers and imports new pages, the trader prices are refreshed, and then the item images. Published hours never change, so a catalog update shows up in the hours exported after it.

A change to a wiki template can affect rendered pages without changing the page's own revision; template dependency tracking is not currently implemented.

The database and image directory are ignored by Git. The workflow keeps `App_Data` between runs in the GitHub Actions cache; if the cache is lost, the next `sync` runs the full import again. The schema is versioned with EF Core migrations, which every command applies at startup.

### Feed values as stats

`FeedStatTable` (`Services/FeedStats.cs`) lists the feed properties that are stored as stats: feed property, stat key, and the wiki item types that get it. `FeedStatSync` runs at the end of the price sync, in the same transaction. Its rows have the context key `feed:<stat key>`, so the wiki import (which only replaces rows with an empty context key) and the price sync (which only replaces its `trader:` rows) never delete them, and each sync replaces only its own. An item whose value is gone from the feed loses the stat. A rule that finds no value at all, or a failed or empty feed, changes nothing. To store another feed value, add a row to the table. A row is a number (`FeedValueKind.Number`: only values above 0 by default; `AllowZero` and `AllowNegative` say that 0 or a negative value is real, as the energy of a bottle of water or the hydration of vodka) or a list (`FeedValueKind.Json`: the list as JSON text, an empty list is a value that says "nothing"; used for `cures` and `stimEffects`). T26 stores the supplies values this way (`SupplyStats`): `medkit_hp`, `medkit_max_heal`, `hp_cost_light_bleed`, `hp_cost_heavy_bleed`, `cures`, `uses_count`, `painkiller_energy`, `painkiller_hydration`, `stim_effects`, `food_energy`, `food_hydration`, `grenade_fragments`, `grenade_explosion_radius`. The wiki importer also reads the wiki's Drinks category (it is next to Food, not below it). Slots, today: `properties.capacity` as `capacity_slots`, for backpacks, bags, chest rigs, armored chest rigs, containers and secure containers (a magazine's capacity is rounds, so it is not stored for those).
