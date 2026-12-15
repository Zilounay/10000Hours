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
        ["ammo"] = 5, ["parts"] = 5, ["quests"] = 3, ["armor"] = 3, ["trader-buys"] = 3, ["trader-sells"] = 3,
        ["slots"] = 2, ["weapons"] = 2, ["caliber"] = 2, ["supplies"] = 2, ["ammo-other"] = 2, ["weight"] = 1,
        ["loot-xp"] = 1, ["parts-other"] = 0,
        ["hideout"] = 0, ["crafts"] = 0, ["barters"] = 0, ["trader-levels"] = 0, ["item-names"] = 0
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
