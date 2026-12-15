using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TenThousandHours.Data;
using TenThousandHours.Questions;

namespace TenThousandHours.Tests;

/// <summary>A temporary catalog database, filled item by item.</summary>
internal sealed class TestCatalog : IDbContextFactory<CatalogDbContext>, IAsyncDisposable
{
    /// <summary>The weights decided in the rework plan.</summary>
    public static readonly IReadOnlyDictionary<string, int> PlanWeights = new Dictionary<string, int>
    {
        ["ammo"] = 5, ["parts"] = 5, ["quests"] = 3, ["armor"] = 3, ["trader-buys"] = 2, ["trader-sells"] = 2,
        ["slots"] = 2, ["weapons"] = 2, ["caliber"] = 2, ["supplies"] = 2, ["ammo-other"] = 2, ["weight"] = 1,
        ["loot-xp"] = 1, ["parts-other"] = 0,
        ["item-names"] = 4, ["crafts"] = 4, ["hideout"] = 3, ["barters"] = 3, ["trader-levels"] = 2
    };

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"tth-catalog-{Guid.NewGuid():N}.db");
    private readonly List<CatalogItem> _items = [];
    private readonly List<ItemStat> _stats = [];
    private readonly List<FeedQuest> _feedQuests = [];
    private readonly List<QuestRecord> _wikiQuests = [];
    private readonly List<FeedRecord> _feedRecords = [];
    private long _nextPageId = 1;

    public static QuizQuestionGenerator CreateGenerator(
        IDbContextFactory<CatalogDbContext> factory,
        IReadOnlyDictionary<string, int>? weights = null,
        IEnumerable<IQuestionSource>? sources = null) =>
        new(
            factory,
            new QuestionWeights(weights ?? PlanWeights),
            NullLogger<QuizQuestionGenerator>.Instance,
            sources ?? QuestionSources.All);

    public CatalogDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<CatalogDbContext>().UseSqlite($"Data Source={_path}").Options);

    /// <summary>Adds an item. A stat value is a number or a text.</summary>
    public CatalogItem Add(string type, string name, params (string Key, object Value)[] stats)
    {
        var id = _nextPageId++;
        var item = new CatalogItem
        {
            PageId = id,
            SourcePage = new WikiSourcePage { PageId = id, Title = name, EntityKind = "item" },
            Name = name,
            CategoryKey = "item",
            IsActive = true
        };
        _items.Add(item);
        foreach (var (key, value) in stats.Prepend(("type", type)))
        {
            _stats.Add(new ItemStat
            {
                Item = item,
                StatCategoryKey = key,
                NumericValue = value is string ? null : Convert.ToDouble(value),
                TextValue = value as string,
                OriginalValue = value.ToString()
            });
        }

        return item;
    }

    /// <summary>A value stored from the feed (T22): its own context key, next to the wiki's row.</summary>
    public void AddFeedValue(CatalogItem item, string key, double value) =>
        _stats.Add(new ItemStat
        {
            Item = item,
            StatCategoryKey = key,
            NumericValue = value,
            ContextKey = "feed:" + key,
            OriginalValue = value.ToString(System.Globalization.CultureInfo.InvariantCulture)
        });

    /// <summary>A list value stored from the feed (T26): <c>cures</c> or <c>stimEffects</c>, as JSON.</summary>
    public void AddFeedJson(CatalogItem item, string key, string json) =>
        _stats.Add(new ItemStat
        {
            Item = item,
            StatCategoryKey = key,
            TextValue = json,
            ContextKey = "feed:" + key,
            OriginalValue = json
        });

    /// <param name="currency">The currency the trader pays or charges in.</param>
    /// <param name="roubles">The feed's priceRUB. Left out, the row looks like one stored before T24.</param>
    public void AddOffer(
        CatalogItem item, string trader, bool playerBuys, double price, string currency = "RUB", double? roubles = null)
    {
        var direction = playerBuys ? "buy-from-trader" : "sell-to-trader";
        _stats.Add(new ItemStat
        {
            Item = item,
            StatCategoryKey = playerBuys ? "trader_buy_price" : "vendor_price",
            NumericValue = price,
            Unit = currency,
            ContextKey = $"trader:{trader}:{direction}:{currency}:level:any",
            ContextJson = roubles is { } value
                ? JsonSerializer.Serialize(new { traderName = trader, priceRub = value })
                : JsonSerializer.Serialize(new { traderName = trader })
        });
    }

    /// <summary>A quest of the game's feed (T23), as the quest sync stores it.</summary>
    public void AddFeedQuest(FeedQuest quest) => _feedQuests.Add(quest);

    /// <summary>A hideout level as the game data sync stores it (T42).</summary>
    public void AddHideoutLevel(QuizHideoutLevel level) => AddFeedRecord(FeedRecordKinds.HideoutLevel, level.Key, level);

    /// <summary>A craft as the game data sync stores it (T42).</summary>
    public void AddCraft(QuizCraft craft) => AddFeedRecord(FeedRecordKinds.Craft, craft.Key, craft);

    /// <summary>A barter as the game data sync stores it (T42).</summary>
    public void AddBarter(QuizBarter barter) => AddFeedRecord(FeedRecordKinds.Barter, barter.Key, barter);

    /// <summary>A trader loyalty level as the game data sync stores it (T42).</summary>
    public void AddTraderLevel(QuizTraderLevel level) => AddFeedRecord(FeedRecordKinds.TraderLevel, level.Key, level);

    private void AddFeedRecord<T>(string kind, string key, T record) =>
        _feedRecords.Add(new FeedRecord
        {
            Kind = kind,
            Key = key,
            Json = GameDataJson.Serialize(record),
            SyncedAtUtc = DateTimeOffset.UnixEpoch
        });

    private static readonly string[] GameItemNames =
    [
        "Spark plug", "Duct tape roll", "Cordless drill", "Pack of nails", "Hunting matches", "Wrench set",
        "Corrugated hose", "Silicone tube", "Gas analyzer", "Power cord", "Circuit board", "Fuel conditioner",
        "Soap bar", "Candle stub", "Salt shaker", "Rusty bolts", "Pliers", "Screwdriver", "Hammer", "Chisel", "Magnet",
        "Tape measure", "Battery pack", "Light bulb", "Water filter", "Toolbox", "Lighter", "Compass", "Flashlight",
        "Kettle", "Thermos", "Padlock", "Antique vase", "Silver chain", "Golden rooster", "Old coin", "Radio set",
        "Router", "Fan unit", "Coil"
    ];

    private static readonly string[] GameItemTypes = ["Household item", "Electronics", "Valuable", "Tool"];

    private readonly List<ExtraImage> _extraImages = [];

    /// <summary>
    /// Small, realistic data for the five categories of T47-T53 (hideout, crafts, barters, trader levels, "Name this
    /// item"): 40 known items with a clean picture, three hideout stations, three craft stations of 16 crafts,
    /// five traders with 20 barters each and four loyalty levels per trader. Every kind can be asked.
    /// </summary>
    public void AddGameData()
    {
        var items = GameItemNames
            .Select((name, index) =>
            {
                var item = Add(GameItemTypes[index % GameItemTypes.Length], name);
                item.PopularityTier = PopularityTier.Known;
                item.ImageStorageKey = $"images/{item.PageId}.webp";
                _extraImages.Add(new ExtraImage { Key = $"clean:{item.PageId}", StorageKey = $"images/{item.PageId}-clean.webp" });
                return item;
            })
            .ToArray();
        RecipeItem Row(int index, double count, bool tool = false) =>
            new($"feed-{items[index % items.Length].PageId}", items[index % items.Length].PageId, count, Tool: tool);

        var counts = new[] { 1, 2, 3, 4, 5, 6, 8, 10, 12, 15, 20, 25 };
        var traders = new[] { "Prapor", "Therapist", "Skier", "Peacekeeper", "Mechanic" };
        var skills = new[] { ("Endurance", "Endurance"), ("Attention", "Attention"), ("Strength", "Strength"), ("Health", "Health") };

        // Hideout: six stations of three levels. Some cost roubles, some need a trader level or a skill.
        for (var station = 0; station < 6; station++)
        {
            for (var level = 1; level <= 3; level++)
            {
                var number = station * 3 + level;
                var rows = Enumerable.Range(0, 5)
                    .Select(index => Row(number * 3 + index * 7, counts[(number + index * 5) % counts.Length]))
                    .ToArray();
                var money = station < 4
                    ? new[] { new MoneyAmount("RUB", 5_000 * number * number + 15_000 * level) }
                    : [];
                var requirement = station == 4
                    ? new[] { new TraderRequirement($"trader-{station}", "Ragman", level + 1) }
                    : [];
                var skill = station == 5 && level > 1
                    ? new[] { new SkillRequirement(skills[level].Item1, skills[level].Item2, level + 1) }
                    : [];
                AddHideoutLevel(new QuizHideoutLevel(
                    $"station-{station}", $"Station {(char)('A' + station)}", $"station-{(char)('a' + station)}", level,
                    rows, money, [], requirement, skill));
            }
        }

        // Crafts: three stations with 16 crafts each; no two have the same inputs.
        var stations = new[] { "Workbench", "Lavatory", "Nutrition Unit" };
        for (var station = 0; station < stations.Length; station++)
        {
            for (var craft = 0; craft < 16; craft++)
            {
                var product = (station * 16 + craft) % items.Length;
                var inputs = new List<RecipeItem>
                {
                    Row(product + 5, 1 + craft % 4),
                    Row(product + 11 + craft, 1 + craft % 3)
                };
                if (craft % 5 == 0)
                {
                    inputs.Add(Row(16, 1, tool: true));
                }

                AddCraft(new QuizCraft(
                    $"craft-{station}-{craft:00}", $"craft-station-{station}", stations[station], 1, 300 + 700 * craft + station * 90,
                    inputs, Row(product, 1 + craft % 2 * 2), [], null, []));
            }
        }

        // Barters: five traders with 20 barters each, one or two inputs, one item given.
        for (var trader = 0; trader < traders.Length; trader++)
        {
            for (var barter = 0; barter < 20; barter++)
            {
                var offer = trader * 7 + barter * 3;
                var inputs = new List<RecipeItem> { Row(offer + 9, 1 + barter % 4) };
                if (barter % 2 == 0)
                {
                    inputs.Add(Row(offer + 17, 1 + barter % 3));
                }

                AddBarter(new QuizBarter(
                    $"barter-{trader}-{barter:00}", $"trader-{trader}", traders[trader], 1 + barter % 3,
                    inputs, Row(offer, 1), null, null));
            }
        }

        // Trader levels: four per trader, with the reputation and player level each needs.
        for (var trader = 0; trader < traders.Length; trader++)
        {
            for (var level = 1; level <= 4; level++)
            {
                AddTraderLevel(new QuizTraderLevel(
                    $"trader-{trader}", traders[trader], level, 4,
                    level == 1 ? 1 : 5 + level * 8 + trader * 3 - (trader + level) % 2,
                    level == 1 ? 0 : Math.Round(0.1 * level * level + 0.15 * trader + 0.05 * level, 2)));
            }
        }
    }

    /// <summary>A quest page of the wiki. Questions never use it.</summary>
    public void AddWikiQuest(string name)
    {
        var id = _nextPageId++;
        _wikiQuests.Add(new QuestRecord
        {
            PageId = id,
            SourcePage = new WikiSourcePage { PageId = id, Title = name, EntityKind = "quest" },
            Name = name
        });
    }

    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        await using var db = CreateDbContext();
        await db.Database.MigrateAsync(cancellationToken);
        db.StatCategories.AddRange(_stats
            .Select(stat => stat.StatCategoryKey)
            .Distinct()
            .Select(key => new StatCategory { Key = key, DisplayName = key }));
        db.CatalogItems.AddRange(_items);
        db.ItemStats.AddRange(_stats);
        db.FeedQuests.AddRange(_feedQuests);
        db.FeedRecords.AddRange(_feedRecords);
        db.ExtraImages.AddRange(_extraImages);
        db.QuestRecords.AddRange(_wikiQuests);
        await db.SaveChangesAsync(cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var path in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            try { File.Delete(path); } catch (IOException) { }
        }

        return ValueTask.CompletedTask;
    }
}
