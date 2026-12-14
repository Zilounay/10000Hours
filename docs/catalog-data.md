# Game catalog storage and updates

## Storage

SQLite lives at `src/TenThousandHours.Generator/App_Data/10000Hours.db` by default (override with `Catalog:DatabasePath`). Item images are downloaded as 256-pixel thumbnails under `App_Data/images` (next to the database); the database stores each item's source image URL and a relative storage key, not the image bytes.

- `WikiSourcePages` uses the MediaWiki page ID as its stable key and tracks the imported revision, latest pending revision, and content hash.
- `CatalogItems` stores an item's name, item category, Tarkov game-item ID, image references, and requirements. The game-item ID links Wiki pages to the price feed without fuzzy name matching.
- `StatCategories` defines canonical statistic keys, display names, value kinds, units, aliases, and comparison mode. Adding an unfamiliar stat means adding a category row, not changing the database schema.
- `ItemStats` stores each item/stat value separately. Numeric values use canonical units. Comparisons use the same `StatCategoryKey` and normalized `ContextKey`; `ContextJson` keeps the qualifiers (for example, trader and loyalty level for a price). `OriginalValue` preserves the wiki's source text.
- `QuestRecords` stores quest requirements, objectives, and rewards as JSON arrays so new kinds can be represented without schema migrations.
- `WikiSyncStates` stores the daily change-feed checkpoint.

Examples of stat keys are `weight`, `recoil`, `damage`, `penetration`, `bullet_velocity`, `healing`, `vendor_price`, and `trader_buy_price`. Trader offers retain their source currency, direction, trader, and (for purchases) loyalty level in their unit and context, so only comparable offers are grouped together.

Requirements, objectives, and rewards are arrays of typed objects. For example, a requirement can be `{ "kind": "trader-level", "target": "Skier", "value": 4, "sourceText": "Skier LL4" }`, and an item reward can be `{ "kind": "item", "itemPageId": 1234, "quantity": 1 }`. Each object keeps a stable `kind` key and structured values; unknown fields and source wording can be retained as JSON for later mapping. Quest rewards that point to an item should reference that item's MediaWiki page ID.

## Initial Tarkov Wiki import

From the `src/TenThousandHours.Generator` folder, run:

```powershell
dotnet run -- import
```

This command discovers item categories (including nested subcategories), weapons, ammunition, weapon mods, gear, medical supplies, food, armor, and quests through the Tarkov Wiki MediaWiki API. It imports page IDs, revisions, source URLs, infobox statistics and requirements, quest descriptions/objectives/rewards, and item images. It exits when the import completes. Run `dotnet run -- sync` to refresh an existing catalog (it runs the import instead when the database is empty). Importing again refreshes the discovered pages and is safe to repeat.

The importer retains each page's revision ID, source URL, and original statistic text. Values that cannot be parsed as a single number remain text rather than being guessed. Numeric values are normalized for recognized units such as item weight. Images retain their source URL and are stored separately from SQLite. Verify the wiki's current content and image license before redistributing imported data or assets.

## Questions

`dotnet run -- export --out <dir>` turns the catalog into the hour files the game reads (format: "Data contracts" in [rework-plan.md](rework-plan.md)). `dotnet run -- sample [count]` prints questions for checking. If no question can be made for a round, for example with an empty catalog, it is written with `"question": null`.

Questions about one item do not name it: the text says "this" (or "this item") and the hour file's `itemName` holds the name, which the game shows above the picture (`null` for comparisons; hours published before this change have no `itemName`). Trader questions never show the loyalty level: all levels of a trader (per currency) form one pool, and an item that the trader sells at two different prices is left out of that pool. Texts: "How much does this cost from Mechanic?", "How much can you sell this to Mechanic for?", "What's the most/cheapest item from Mechanic?", "What's the most expensive/cheapest item to sell to Mechanic?". Accuracy stats (`accuracy`, `checkaccuracy`) are never asked about; bleed chances read "heavy bleed chance" and "light bleed chance".

The question generator creates numeric stat-value questions and highest/lowest comparisons, sampling close distractors and only comparing matching item categories, stat keys, units, and contexts. Exam XP, checkmodifier, durability burn, and cooling stats remain in storage but are excluded from questions. Weapon-mod questions are limited to muzzle devices, foregrips, and sights/scopes; other weapon mods are omitted from stat and price questions. Answer order is deterministic per game and round. Comparison results show the measured stat for every item. The export copies the images its questions use to `images/{pageId}.{ext}`.

## Source and update flow

The source is the Tarkov Wiki's MediaWiki API. The initial import creates one `WikiSourcePages` row for each successfully parsed item or quest page, recording its page ID, revision ID, timestamp, and canonical URL.

Trader offers come from Tarkov.dev's public JSON data: [`regular/items`](https://json.tarkov.dev/regular/items) provides `sellToTrader` offers (what a trader pays the player) and `buyFromTrader` offers (what the player pays a trader), while [`regular/traders_en`](https://json.tarkov.dev/regular/traders_en) maps trader IDs to English names. Prices are matched using the Wiki infobox `node` ID and Tarkov.dev item ID. The source currency is retained (for example, Peacekeeper prices are shown in USD); converted RUB values are used only when the source currency amount is unavailable. Purchase offers retain their minimum trader level. Ref buyback offers are omitted from quiz questions. Each successful sync replaces the stored trader-offer rows as one database transaction; an unavailable or malformed feed does not erase the previous prices. The initial Wiki import and daily update both refresh prices. To refresh prices without re-importing the Wiki, run:

```powershell
dotnet run -- prices
```

Run the Wiki import once after updating to populate game-item IDs before using the price-only command.

The `Rounds` GitHub workflow runs `sync` and then `export` twice a day. `sync` queries the global Recent Changes API from the last successful scan (with a small overlap), follows API continuation tokens, and compares changed page IDs with tracked source pages. Changed pages are fetched and re-parsed, a category scan discovers and imports new pages, and the trader prices are refreshed. Published hours never change, so a catalog update shows up in the hours exported after it.

A change to a wiki template can affect rendered pages without changing the page's own revision; template dependency tracking is not currently implemented.

The database and image directory are ignored by Git. The workflow keeps `App_Data` between runs in the GitHub Actions cache; if the cache is lost, the next `sync` runs the full import again. The schema is versioned with EF Core migrations, which every command applies at startup.
