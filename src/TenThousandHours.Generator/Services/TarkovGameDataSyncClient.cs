using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TenThousandHours.Data;
using TenThousandHours.Questions;

namespace TenThousandHours.Services;

/// <summary>
/// Stores the hideout stations, crafts, barters and trader levels of the Tarkov.dev feeds (<c>regular/hideout</c>,
/// <c>crafts</c>, <c>barters</c>, <c>traders</c> and the English texts <c>hideout_en</c>, <c>traders_en</c>) as
/// <see cref="FeedRecord"/> rows, like the quests: each kind is replaced as one transaction, and an unavailable or
/// empty feed keeps the stored rows of that kind. Items are matched to the catalog with <see cref="FeedItemMatcher"/>:
/// a weapon preset maps to the page of its base weapon, and money becomes a currency code. Every record is stored,
/// also the ones that no question can use: what is left out is decided when the catalog is loaded.
/// </summary>
public sealed class TarkovGameDataSyncClient(
    TarkovFeedSource feedSource,
    IDbContextFactory<CatalogDbContext> dbContextFactory,
    QuizQuestionGenerator questionGenerator,
    ILogger<TarkovGameDataSyncClient> logger)
{
    internal const string HideoutEndpoint = "regular/hideout";
    internal const string HideoutTextsEndpoint = "regular/hideout_en";
    internal const string CraftsEndpoint = "regular/crafts";
    internal const string BartersEndpoint = "regular/barters";
    internal const string TradersEndpoint = "regular/traders";
    internal const string TraderTextsEndpoint = "regular/traders_en";

    /// <summary>The currencies a hideout level costs, by the game's item ID.</summary>
    internal static readonly IReadOnlyDictionary<string, string> CurrencyByItemId =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["5449016a4bdc2d6f028b456f"] = "RUB",
            ["5696686a4bdc2da3298b456a"] = "USD",
            ["569668774bdc2da2298b4568"] = "EUR"
        };

    /// <summary>
    /// Refreshes all four kinds. A kind that fails is skipped and the others still go on; the failures are thrown
    /// together at the end, so a command fails while the sync (which only warns) keeps what it has.
    /// </summary>
    public async Task SyncAsync(CancellationToken cancellationToken)
    {
        var feed = await feedSource.GetItemsAsync(cancellationToken);
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var catalogItems = await dbContext.CatalogItems
            .AsNoTracking()
            .Select(item => new CatalogItemRef(item.PageId, item.GameItemId, item.Name, item.IsActive))
            .ToListAsync(cancellationToken);
        var matcher = FeedItemMatcher.Create(feed, catalogItems);
        var syncedAt = DateTimeOffset.UtcNow;

        var failures = new List<Exception>();
        var hideout = await TryKindAsync("hideout", failures, () => ReadAsync(
            [HideoutEndpoint, HideoutTextsEndpoint, TraderTextsEndpoint],
            documents => ConvertHideout(
                documents[0].RootElement, documents[1].RootElement, documents[2].RootElement, feed, matcher),
            FeedRecordKinds.HideoutLevel, syncedAt, dbContext, cancellationToken));
        var crafts = await TryKindAsync("crafts", failures, () => ReadAsync(
            [CraftsEndpoint, HideoutEndpoint, HideoutTextsEndpoint],
            documents => ConvertCrafts(
                documents[0].RootElement, documents[1].RootElement, documents[2].RootElement, feed, matcher),
            FeedRecordKinds.Craft, syncedAt, dbContext, cancellationToken));
        var barters = await TryKindAsync("barters", failures, () => ReadAsync(
            [BartersEndpoint, TraderTextsEndpoint],
            documents => ConvertBarters(documents[0].RootElement, documents[1].RootElement, feed, matcher),
            FeedRecordKinds.Barter, syncedAt, dbContext, cancellationToken));
        var traders = await TryKindAsync("trader levels", failures, () => ReadAsync(
            [TradersEndpoint, TraderTextsEndpoint],
            documents => ConvertTraderLevels(documents[0].RootElement, documents[1].RootElement),
            FeedRecordKinds.TraderLevel, syncedAt, dbContext, cancellationToken));

        questionGenerator.RefreshCatalog();
        logger.LogInformation(
            "Synchronized {Levels} hideout levels, {Crafts} crafts, {Barters} barters and {TraderLevels} trader levels of {Traders} traders"
            + " ({Unmatched} hideout levels, crafts and barters have an item that no catalog item matches).",
            hideout?.Count ?? 0,
            crafts?.Count ?? 0,
            barters?.Count ?? 0,
            traders?.Count ?? 0,
            traders?.Select(level => level.TraderId).Distinct().Count() ?? 0,
            (hideout?.Count(level => level.Items.Any(item => item.PageId is null)) ?? 0)
            + (crafts?.Count(craft => craft.Items.Append(craft.Product).Any(item => item.PageId is null)) ?? 0)
            + (barters?.Count(barter => barter.Items.Append(barter.Offer).Any(item => item.PageId is null)) ?? 0));

        if (failures.Count > 0)
        {
            throw failures.Count == 1 ? failures[0] : new AggregateException(failures);
        }
    }

    private async Task<IReadOnlyList<T>?> TryKindAsync<T>(
        string name,
        List<Exception> failures,
        Func<Task<IReadOnlyList<T>>> sync)
    {
        try
        {
            return await sync();
        }
        catch (Exception exception) when (exception is not OperationCanceledException { CancellationToken.IsCancellationRequested: true })
        {
            logger.LogWarning(exception, "The {Kind} feed could not be synchronized; the stored rows stay as they are.", name);
            failures.Add(exception);
            return null;
        }
    }

    private async Task<IReadOnlyList<T>> ReadAsync<T>(
        string[] endpoints,
        Func<JsonDocument[], IReadOnlyList<T>> convert,
        string kind,
        DateTimeOffset syncedAt,
        CatalogDbContext dbContext,
        CancellationToken cancellationToken)
        where T : IGameDataRecord
    {
        // The documents belong to the feed source (shared by the other kinds and the other syncs): not disposed here.
        var documents = await Task.WhenAll(endpoints.Select(endpoint => feedSource.GetDocumentAsync(endpoint, cancellationToken)));
        var records = convert(documents);
        if (records.Count == 0)
        {
            throw new InvalidDataException($"The Tarkov {kind} feed had no records.");
        }

        var rows = new List<FeedRecord>(records.Count);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            if (keys.Add(record.Key))
            {
                rows.Add(new FeedRecord { Kind = kind, Key = record.Key, Json = GameDataJson.Serialize(record), SyncedAtUtc = syncedAt });
            }
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.FeedRecords.Where(record => record.Kind == kind).ExecuteDeleteAsync(cancellationToken);
        dbContext.FeedRecords.AddRange(rows);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        dbContext.ChangeTracker.Clear();
        return records;
    }

    // ---- Converting the feeds ----

    /// <summary>The levels of all stations. A station without an English name is left out.</summary>
    internal static IReadOnlyList<QuizHideoutLevel> ConvertHideout(
        JsonElement hideoutRoot,
        JsonElement hideoutTextsRoot,
        JsonElement traderTextsRoot,
        TarkovFeedItems feed,
        FeedItemMatcher matcher)
    {
        var texts = GetData(hideoutTextsRoot);
        var stations = ReadStations(hideoutRoot, texts);
        var traderNames = ReadNames(GetData(traderTextsRoot), " Nickname");
        var levels = new List<QuizHideoutLevel>();
        foreach (var station in Enumerate(GetData(hideoutRoot)))
        {
            if (ReadString(station, "id") is not { Length: > 0 } stationId || !stations.TryGetValue(stationId, out var name))
            {
                continue;
            }

            foreach (var level in Enumerate(station.TryGetProperty("levels", out var found) ? found : default))
            {
                if (ReadInt(level, "level") is not { } number)
                {
                    continue;
                }

                var items = new List<RecipeItem>();
                var money = new List<MoneyAmount>();
                foreach (var requirement in Enumerate(level.TryGetProperty("itemRequirements", out var itemRows) ? itemRows : default))
                {
                    if (ReadString(requirement, "item") is not { } itemId || ReadDouble(requirement, "count") is not { } count)
                    {
                        continue;
                    }

                    if (CurrencyByItemId.TryGetValue(itemId, out var currency))
                    {
                        money.Add(new MoneyAmount(currency, count));
                    }
                    else
                    {
                        items.Add(ToRecipeItem(itemId, count, requirement, feed, matcher));
                    }
                }

                levels.Add(new QuizHideoutLevel(
                    stationId,
                    name.Name,
                    name.NormalizedName,
                    number,
                    items,
                    money,
                    ReadStationRequirements(level, stations),
                    ReadTraderRequirements(level, traderNames),
                    ReadSkillRequirements(level, texts)));
            }
        }

        return levels
            .OrderBy(level => level.StationId, StringComparer.Ordinal)
            .ThenBy(level => level.Level)
            .ToArray();
    }

    internal static IReadOnlyList<QuizCraft> ConvertCrafts(
        JsonElement craftsRoot,
        JsonElement hideoutRoot,
        JsonElement hideoutTextsRoot,
        TarkovFeedItems feed,
        FeedItemMatcher matcher)
    {
        var stations = ReadStations(hideoutRoot, GetData(hideoutTextsRoot));
        var crafts = new List<QuizCraft>();
        foreach (var craft in Enumerate(GetData(craftsRoot)))
        {
            if (ReadString(craft, "id") is not { Length: > 0 } id
                || ReadString(craft, "station") is not { } stationId
                || !stations.TryGetValue(stationId, out var station)
                || ReadInt(craft, "level") is not { } level
                || !craft.TryGetProperty("productItem", out var productRow)
                || ReadString(productRow, "item") is not { } productId)
            {
                continue;
            }

            var items = new List<RecipeItem>();
            foreach (var requirement in Enumerate(craft.TryGetProperty("requiredItems", out var rows) ? rows : default))
            {
                if (ReadString(requirement, "item") is { } itemId && ReadDouble(requirement, "count") is { } count)
                {
                    items.Add(ToRecipeItem(itemId, count, requirement, feed, matcher));
                }
            }

            crafts.Add(new QuizCraft(
                id,
                stationId,
                station.Name,
                level,
                ReadInt(craft, "duration") ?? 0,
                items,
                ToRecipeItem(productId, ReadDouble(productRow, "count") ?? 1, productRow, feed, matcher),
                ReadItemIds(craft, "requiredQuestItems"),
                ReadString(craft, "taskUnlock"),
                ReadStrings(craft, "gameEditions")));
        }

        return crafts.OrderBy(craft => craft.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>All barters, also the ones of Ref: that trader is left out when the catalog is loaded.</summary>
    internal static IReadOnlyList<QuizBarter> ConvertBarters(
        JsonElement bartersRoot,
        JsonElement traderTextsRoot,
        TarkovFeedItems feed,
        FeedItemMatcher matcher)
    {
        var traderNames = ReadNames(GetData(traderTextsRoot), " Nickname");
        var barters = new List<QuizBarter>();
        foreach (var barter in Enumerate(GetData(bartersRoot)))
        {
            if (ReadString(barter, "id") is not { Length: > 0 } id
                || ReadString(barter, "trader") is not { } traderId
                || !traderNames.TryGetValue(traderId, out var trader)
                || !barter.TryGetProperty("offeredItem", out var offerRow)
                || ReadString(offerRow, "item") is not { } offerId)
            {
                continue;
            }

            var items = new List<RecipeItem>();
            foreach (var requirement in Enumerate(barter.TryGetProperty("requiredItems", out var rows) ? rows : default))
            {
                if (ReadString(requirement, "item") is { } itemId && ReadDouble(requirement, "count") is { } count)
                {
                    items.Add(ToRecipeItem(itemId, count, requirement, feed, matcher));
                }
            }

            barters.Add(new QuizBarter(
                id,
                traderId,
                trader,
                ReadInt(barter, "minTraderLevel") ?? 1,
                items,
                ToRecipeItem(offerId, ReadDouble(offerRow, "count") ?? 1, offerRow, feed, matcher),
                ReadString(barter, "taskUnlock"),
                ReadInt(barter, "buyLimit")));
        }

        return barters.OrderBy(barter => barter.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Every loyalty level of every trader (also level 1, Fence and the one-level traders).</summary>
    internal static IReadOnlyList<QuizTraderLevel> ConvertTraderLevels(JsonElement tradersRoot, JsonElement traderTextsRoot)
    {
        var traderNames = ReadNames(GetData(traderTextsRoot), " Nickname");
        var result = new List<QuizTraderLevel>();
        foreach (var trader in Enumerate(GetData(tradersRoot)))
        {
            if (ReadString(trader, "id") is not { Length: > 0 } id || !traderNames.TryGetValue(id, out var name))
            {
                continue;
            }

            var levels = Enumerate(trader.TryGetProperty("levels", out var found) ? found : default)
                .Where(level => ReadInt(level, "level") is not null)
                .ToArray();
            result.AddRange(levels.Select(level => new QuizTraderLevel(
                id,
                name,
                ReadInt(level, "level")!.Value,
                levels.Length,
                ReadInt(level, "requiredPlayerLevel") ?? 0,
                ReadDouble(level, "requiredReputation") ?? 0)));
        }

        return result
            .OrderBy(level => level.TraderId, StringComparer.Ordinal)
            .ThenBy(level => level.Level)
            .ToArray();
    }

    // ---- Pieces ----

    private sealed record Station(string Name, string NormalizedName);

    private static Dictionary<string, Station> ReadStations(JsonElement hideoutRoot, JsonElement texts)
    {
        var stations = new Dictionary<string, Station>(StringComparer.OrdinalIgnoreCase);
        foreach (var station in Enumerate(GetData(hideoutRoot)))
        {
            if (ReadString(station, "id") is { Length: > 0 } id
                && ReadString(station, "name") is { } key
                && ReadText(texts, key) is { } name)
            {
                stations[id] = new Station(name, ReadString(station, "normalizedName") ?? name.ToLowerInvariant());
            }
        }

        return stations;
    }

    private static List<StationRequirement> ReadStationRequirements(JsonElement level, Dictionary<string, Station> stations)
    {
        var result = new List<StationRequirement>();
        foreach (var requirement in Enumerate(level.TryGetProperty("stationLevelRequirements", out var rows) ? rows : default))
        {
            if (ReadString(requirement, "station") is { } id
                && stations.TryGetValue(id, out var station)
                && ReadInt(requirement, "level") is { } number)
            {
                result.Add(new StationRequirement(id, station.Name, number));
            }
        }

        return result;
    }

    private static List<TraderRequirement> ReadTraderRequirements(JsonElement level, Dictionary<string, string> traderNames)
    {
        var result = new List<TraderRequirement>();
        foreach (var requirement in Enumerate(level.TryGetProperty("traderRequirements", out var rows) ? rows : default))
        {
            // The feed only has "level >= n" requirements. Anything else is not a loyalty level.
            if (ReadString(requirement, "requirementType") is "level"
                && ReadString(requirement, "trader") is { } id
                && traderNames.TryGetValue(id, out var trader)
                && ReadInt(requirement, "value") is { } number)
            {
                result.Add(new TraderRequirement(id, trader, number));
            }
        }

        return result;
    }

    private static List<SkillRequirement> ReadSkillRequirements(JsonElement level, JsonElement texts)
    {
        var result = new List<SkillRequirement>();
        foreach (var requirement in Enumerate(level.TryGetProperty("skillRequirements", out var rows) ? rows : default))
        {
            if (ReadString(requirement, "skill") is { } skill && ReadInt(requirement, "level") is { } number)
            {
                result.Add(new SkillRequirement(skill, ReadText(texts, skill) ?? skill, number));
            }
        }

        return result;
    }

    private static RecipeItem ToRecipeItem(
        string feedItemId,
        double count,
        JsonElement row,
        TarkovFeedItems feed,
        FeedItemMatcher matcher)
    {
        var item = feed.Get(feedItemId);
        var isPreset = item?.IsPreset == true;
        long? pageId = null;
        if (isPreset)
        {
            // A preset shares its base weapon's wiki page and is never matched itself.
            if (item!.Json.TryGetProperty("properties", out var properties)
                && ReadString(properties, "baseItem") is { } baseItem)
            {
                pageId = matcher.PageIdFor(baseItem);
            }
        }
        else if (item is not null)
        {
            pageId = matcher.PageIdFor(feedItemId);
        }

        var attributes = row.ValueKind == JsonValueKind.Object && row.TryGetProperty("attributes", out var found)
            && found.ValueKind == JsonValueKind.Object
                ? found
                : default;
        return new RecipeItem(
            feedItemId,
            pageId,
            count,
            isPreset,
            FoundInRaid: ReadBool(attributes, "foundInRaid"),
            Tool: ReadBool(attributes, "tool") || ReadBool(attributes, "functional"),
            MinLevel: ReadInt(attributes, "minLevel"));
    }

    private static List<string> ReadItemIds(JsonElement element, string name) =>
        Enumerate(element.TryGetProperty(name, out var rows) ? rows : default)
            .Select(row => ReadString(row, "item"))
            .OfType<string>()
            .ToList();

    private static List<string> ReadStrings(JsonElement element, string name) =>
        Enumerate(element.TryGetProperty(name, out var rows) ? rows : default)
            .Where(row => row.ValueKind == JsonValueKind.String)
            .Select(row => row.GetString()!)
            .ToList();

    private static IEnumerable<JsonElement> Enumerate(JsonElement collection) =>
        collection.ValueKind switch
        {
            JsonValueKind.Array => collection.EnumerateArray(),
            JsonValueKind.Object => collection.EnumerateObject().Select(property => property.Value),
            _ => []
        };

    private static JsonElement GetData(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
        {
            throw new InvalidDataException("A Tarkov game data response is missing the data object.");
        }

        return data;
    }

    /// <summary>The English text of a translation key, or null when there is none (or it is empty).</summary>
    private static string? ReadText(JsonElement texts, string key) =>
        texts.ValueKind == JsonValueKind.Object
        && texts.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(value.GetString())
            ? ItemNames.CollapseSpaces(value.GetString()!)
            : null;

    private static Dictionary<string, string> ReadNames(JsonElement texts, string suffix)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (texts.ValueKind != JsonValueKind.Object)
        {
            return names;
        }

        foreach (var property in texts.EnumerateObject())
        {
            if (property.Name.EndsWith(suffix, StringComparison.Ordinal)
                && property.Value.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(property.Value.GetString()))
            {
                names[property.Name[..^suffix.Length]] = property.Value.GetString()!.Trim();
            }
        }

        return names;
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static double? ReadDouble(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out var number)
            ? number
            : null;

    private static int? ReadInt(JsonElement element, string name) =>
        ReadDouble(element, name) is { } number && number == Math.Floor(number) && Math.Abs(number) < int.MaxValue
            ? (int)number
            : null;

    private static bool ReadBool(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.True;
}
