using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TenThousandHours.Data;
using TenThousandHours.Services;

namespace TenThousandHours.Questions;

/// <summary>An active catalog item with its stats (by stat key).</summary>
/// <param name="Tier">How well known it is. Familiar until the first popularity sync.</param>
public sealed record QuizItem(
    long PageId,
    string Name,
    string? ShortName,
    string Type,
    bool HasImage,
    IReadOnlyDictionary<string, double> Numbers,
    IReadOnlyDictionary<string, string> Texts,
    string? FeedShortName = null,
    PopularityTier Tier = PopularityTier.Familiar)
{
    /// <summary>The same for all colour variants of an item: two of them never share a question.</summary>
    public string VariantKey { get; } = ItemVariants.GetVariantKey(Name);

    /// <summary>The page id, as the key for <see cref="QuestionKind.Create{T}"/>.</summary>
    public string Key => PageId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The picture to show with the item, or null when it has none.</summary>
    public long? ImagePageId => HasImage ? PageId : null;
}

/// <param name="PlayerBuys">True: what the trader charges. False: what the trader pays.</param>
/// <param name="Roubles">
/// The offer in roubles, the feed's own <c>priceRUB</c> (what makes offers in different currencies comparable).
/// A rouble offer is its own value. Null for a foreign-currency offer stored before the sync kept the value:
/// nothing may guess a rate for it.
/// </param>
public sealed record TraderOffer(
    QuizItem Item,
    string Trader,
    bool PlayerBuys,
    double Price,
    string Currency,
    double? Roubles = null);

/// <param name="Text">The English text of the objective.</param>
/// <param name="Type">The feed's objective type ("shoot", "visit", "giveItem"...).</param>
/// <param name="Maps">The maps the objective is on (English names, as the feed has them).</param>
public sealed record QuizObjective(string Text, string Type, bool Optional, IReadOnlyList<string> Maps);

/// <param name="TaskId">The game's task ID. Two quests can share a name (BEAR and USEC versions).</param>
/// <param name="Requirements">The quests (task IDs) that must be done first, with the statuses they need.</param>
/// <param name="RewardItems">Catalog page IDs of the items given when the quest is finished (no money).</param>
/// <param name="RelatedItems">Catalog page IDs of everything that has to do with a reward, in any form.</param>
public sealed record QuizQuest(
    string TaskId,
    string Name,
    string Trader,
    string? Faction,
    string? Map,
    IReadOnlyList<QuizObjective> Objectives,
    IReadOnlyList<QuestRequirement> Requirements,
    IReadOnlyList<long> RewardItems,
    IReadOnlyList<long> RelatedItems);

public sealed record QuestRequirement(string TaskId, IReadOnlyList<string> Statuses);

/// <summary>Everything questions are made of, loaded once. The lists have a fixed order.</summary>
public sealed record QuestionCatalog(IReadOnlyList<QuizItem> Items, IReadOnlyList<TraderOffer> Offers)
{
    /// <summary>The quests of the game's feed (T23). Never the wiki's quest pages.</summary>
    public IReadOnlyList<QuizQuest> Quests { get; init; } = [];

    /// <summary>The hideout station levels (T42). <see cref="QuizHideoutLevel.Usable"/> says whether questions may use one.</summary>
    public IReadOnlyList<QuizHideoutLevel> HideoutLevels { get; init; } = [];

    /// <summary>
    /// Every craft of the feed, also the ones no question uses: the invalid-craft check needs all of them.
    /// </summary>
    public IReadOnlyList<QuizCraft> Crafts { get; init; } = [];

    /// <summary>The trader barters, without the barters of Ref (the Arena trader, who takes GP coins).</summary>
    public IReadOnlyList<QuizBarter> Barters { get; init; } = [];

    /// <summary>Every loyalty level of every trader. A question picks the traders it wants.</summary>
    public IReadOnlyList<QuizTraderLevel> TraderLevels { get; init; } = [];

    /// <summary>
    /// The clean pictures (<c>ExtraImages</c> key <c>clean:{pageId}</c>) that were downloaded: page id to file name. Only
    /// "Name this item" uses them; whether the file is still on disk is checked where the image folder is known.
    /// </summary>
    public IReadOnlyDictionary<long, string> CleanImages { get; init; } = new Dictionary<long, string>();

    /// <summary>The trader whose barters are not loaded (Arena, GP coins).</summary>
    internal const string ExcludedBarterTrader = "Ref";

    private const string TraderPaysStatKey = "vendor_price";
    private const string TraderChargesStatKey = "trader_buy_price";

    /// <summary>
    /// Items without a type (ammo packs) are left out: nothing can be compared or named by type. So are the types that
    /// are never used (posters, armbands...): see <see cref="PageSkipRules.NeverUsedTypes"/>.
    /// </summary>
    public static async Task<QuestionCatalog> LoadAsync(IDbContextFactory<CatalogDbContext> dbContextFactory)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync();
        var stats = await dbContext.ItemStats
            .AsNoTracking()
            .Where(stat => stat.Item.IsActive
                && stat.StatCategoryKey != TraderPaysStatKey
                && stat.StatCategoryKey != TraderChargesStatKey)
            .OrderBy(stat => stat.ItemPageId)
            .ThenBy(stat => stat.StatCategoryKey)
            .ThenBy(stat => stat.ContextKey)
            .Select(stat => new
            {
                stat.ItemPageId,
                stat.StatCategoryKey,
                stat.NumericValue,
                Text = stat.OriginalValue ?? stat.TextValue
            })
            .ToListAsync();
        var statsByItem = stats.ToLookup(stat => stat.ItemPageId);

        var rows = await dbContext.CatalogItems
            .AsNoTracking()
            .Where(item => item.IsActive)
            .OrderBy(item => item.PageId)
            .Select(item => new
            {
                item.PageId,
                item.Name,
                item.ShortName,
                item.FeedShortName,
                HasImage = item.ImageStorageKey != null,
                item.PopularityTier
            })
            .ToListAsync();
        var items = new List<QuizItem>(rows.Count);
        foreach (var row in rows)
        {
            var numbers = new Dictionary<string, double>(StringComparer.Ordinal);
            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var stat in statsByItem[row.PageId])
            {
                if (stat.NumericValue is { } number)
                {
                    numbers.TryAdd(stat.StatCategoryKey, number);
                }

                if (!string.IsNullOrWhiteSpace(stat.Text))
                {
                    texts.TryAdd(stat.StatCategoryKey, stat.Text.Trim());
                }
            }

            if (texts.TryGetValue("type", out var type) && !PageSkipRules.IsNeverUsedType(type))
            {
                items.Add(new QuizItem(
                    row.PageId, row.Name, row.ShortName, ItemTypes.Normalize(type), row.HasImage, numbers, texts, row.FeedShortName,
                    row.PopularityTier ?? PopularityTier.Familiar));
            }
        }

        var usable = items.Select(item => item.PageId).ToHashSet();
        var feedRecords = await dbContext.FeedRecords
            .AsNoTracking()
            .OrderBy(record => record.Kind)
            .ThenBy(record => record.Key)
            .ToListAsync();
        return new QuestionCatalog(items, await LoadOffersAsync(dbContext, items))
        {
            Quests = await LoadQuestsAsync(dbContext),
            HideoutLevels = ReadRecords<QuizHideoutLevel>(feedRecords, FeedRecordKinds.HideoutLevel)
                .Select(level => level with { Usable = level.Items.All(item => IsUsable(item, usable)) })
                .ToArray(),
            Crafts = ReadRecords<QuizCraft>(feedRecords, FeedRecordKinds.Craft)
                .Select(craft => craft with
                {
                    Usable = craft.Items.Append(craft.Product).All(item => IsUsable(item, usable))
                })
                .ToArray(),
            Barters = ReadRecords<QuizBarter>(feedRecords, FeedRecordKinds.Barter)
                .Where(barter => !string.Equals(barter.Trader, ExcludedBarterTrader, StringComparison.OrdinalIgnoreCase))
                .Select(barter => barter with
                {
                    Usable = barter.Items.Append(barter.Offer).All(item => IsUsable(item, usable))
                })
                .ToArray(),
            TraderLevels = ReadRecords<QuizTraderLevel>(feedRecords, FeedRecordKinds.TraderLevel).ToArray(),
            CleanImages = await LoadCleanImagesAsync(dbContext)
        };
    }

    private static async Task<IReadOnlyDictionary<long, string>> LoadCleanImagesAsync(CatalogDbContext dbContext)
    {
        const string prefix = "clean:";
        var rows = await dbContext.ExtraImages
            .AsNoTracking()
            .Where(image => image.Key.StartsWith(prefix) && image.StorageKey != null)
            .Select(image => new { image.Key, image.StorageKey })
            .ToListAsync();
        var images = new Dictionary<long, string>();
        foreach (var row in rows)
        {
            if (long.TryParse(row.Key[prefix.Length..], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var pageId))
            {
                images[pageId] = Path.GetFileName(row.StorageKey!);
            }
        }

        return images;
    }

    /// <summary>An item is usable when it matched an active catalog item whose type is in use (those are in <paramref name="usable"/>).</summary>
    private static bool IsUsable(RecipeItem item, IReadOnlySet<long> usable) =>
        item.PageId is { } pageId && usable.Contains(pageId);

    private static IEnumerable<T> ReadRecords<T>(IReadOnlyList<FeedRecord> records, string kind) =>
        records.Where(record => record.Kind == kind).Select(record => GameDataJson.Deserialize<T>(record.Json));

    private static async Task<IReadOnlyList<QuizQuest>> LoadQuestsAsync(CatalogDbContext dbContext)
    {
        var rows = await dbContext.FeedQuests.AsNoTracking().OrderBy(quest => quest.TaskId).ToListAsync();
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        return rows
            .Select(row => new QuizQuest(
                row.TaskId,
                row.Name,
                row.TraderName,
                row.FactionName,
                row.MapName,
                JsonSerializer.Deserialize<List<QuizObjective>>(row.ObjectivesJson, options) ?? [],
                JsonSerializer.Deserialize<List<QuestRequirement>>(row.RequirementsJson, options) ?? [],
                JsonSerializer.Deserialize<List<long>>(row.RewardItemPageIdsJson, options) ?? [],
                JsonSerializer.Deserialize<List<long>>(row.RelatedItemPageIdsJson, options) ?? []))
            .ToArray();
    }

    private static async Task<IReadOnlyList<TraderOffer>> LoadOffersAsync(
        CatalogDbContext dbContext,
        IReadOnlyList<QuizItem> items)
    {
        var rows = await dbContext.ItemStats
            .AsNoTracking()
            .Where(stat => stat.Item.IsActive
                && (stat.StatCategoryKey == TraderPaysStatKey || stat.StatCategoryKey == TraderChargesStatKey)
                && stat.NumericValue > 0
                && stat.ContextKey.StartsWith("trader:"))
            .OrderBy(stat => stat.ItemPageId)
            .ThenBy(stat => stat.StatCategoryKey)
            .ThenBy(stat => stat.ContextKey)
            .Select(stat => new
            {
                stat.ItemPageId,
                stat.StatCategoryKey,
                Price = stat.NumericValue!.Value,
                stat.Unit,
                stat.ContextJson
            })
            .ToListAsync();

        var itemsById = items.ToDictionary(item => item.PageId);
        return rows
            .Where(row => itemsById.ContainsKey(row.ItemPageId))
            .Select(row => (Row: row, Context: ReadContext(row.ContextJson)))
            .Where(offer => offer.Context.Trader is not null)
            .Select(offer =>
            {
                var currency = offer.Row.Unit ?? string.Empty;
                return new TraderOffer(
                    itemsById[offer.Row.ItemPageId],
                    offer.Context.Trader!,
                    offer.Row.StatCategoryKey == TraderChargesStatKey,
                    offer.Row.Price,
                    currency,
                    offer.Context.PriceRub
                        ?? (string.Equals(currency, "RUB", StringComparison.OrdinalIgnoreCase) ? offer.Row.Price : null));
            })
            .ToArray();
    }

    private static (string? Trader, double? PriceRub) ReadContext(string contextJson)
    {
        using var document = JsonDocument.Parse(contextJson);
        var root = document.RootElement;
        var trader = root.TryGetProperty("traderName", out var traderName) && traderName.ValueKind == JsonValueKind.String
            ? traderName.GetString()
            : null;
        double? priceRub = root.TryGetProperty("priceRub", out var rub)
            && rub.ValueKind == JsonValueKind.Number
            && rub.TryGetDouble(out var value)
            && value > 0
                ? value
                : null;
        return (trader, priceRub);
    }
}
