using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TenThousandHours.Data;
using TenThousandHours.Questions;

namespace TenThousandHours.Services;

/// <summary>
/// Stores the quests of Tarkov.dev's <c>regular/tasks</c> feed (and the English texts in <c>regular/tasks_en</c>)
/// for the quest questions, like the prices: the table is replaced as one transaction, and an unavailable or empty
/// feed changes nothing (the caller logs a warning and goes on). Rewards are matched to catalog items with
/// <see cref="FeedItemMatcher"/>, so the quest questions never touch the wiki's quest pages.
/// </summary>
public sealed class TarkovQuestSyncClient(
    IHttpClientFactory httpClientFactory,
    TarkovFeedSource feedSource,
    IDbContextFactory<CatalogDbContext> dbContextFactory,
    QuizQuestionGenerator questionGenerator,
    ILogger<TarkovQuestSyncClient> logger)
{
    internal const string TasksEndpoint = "regular/tasks";
    private const string TaskTextsEndpoint = "regular/tasks_en";
    private const string MapsEndpoint = "regular/maps_en";
    private const string TradersEndpoint = "regular/traders_en";

    /// <summary>The feed's category of roubles, dollars and euros: money is not an item.</summary>
    internal const string MoneyCategoryId = "543be5dd4bdc2deb348b4569";

    public async Task SyncQuestsAsync(CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("tarkov-price-data");
        var itemsTask = feedSource.GetItemsAsync(cancellationToken);
        var tasksTask = feedSource.GetDocumentAsync(TasksEndpoint, cancellationToken);
        var textsTask = GetJsonAsync(client, TaskTextsEndpoint, cancellationToken);
        var mapsTask = GetJsonAsync(client, MapsEndpoint, cancellationToken);
        var tradersTask = GetJsonAsync(client, TradersEndpoint, cancellationToken);
        await Task.WhenAll(itemsTask, tasksTask, textsTask, mapsTask, tradersTask);

        var feed = await itemsTask;
        // Shared with the popularity sync, so not disposed here.
        var tasksDocument = await tasksTask;
        using var textsDocument = await textsTask;
        using var mapsDocument = await mapsTask;
        using var tradersDocument = await tradersTask;

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var catalogItems = await dbContext.CatalogItems
            .AsNoTracking()
            .Select(item => new CatalogItemRef(item.PageId, item.GameItemId, item.Name, item.IsActive))
            .ToListAsync(cancellationToken);
        var matcher = FeedItemMatcher.Create(feed, catalogItems);

        var quests = Convert(
            tasksDocument.RootElement,
            textsDocument.RootElement,
            ReadNames(mapsDocument.RootElement, " Name"),
            ReadNames(tradersDocument.RootElement, " Nickname"),
            feed,
            matcher,
            DateTimeOffset.UtcNow);
        if (quests.Count == 0)
        {
            throw new InvalidDataException("The Tarkov quest feed had no quests with an English name.");
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.FeedQuests.ExecuteDeleteAsync(cancellationToken);
        dbContext.FeedQuests.AddRange(quests);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        questionGenerator.RefreshCatalog();
        logger.LogInformation("Synchronized {QuestCount} Tarkov quests.", quests.Count);
    }

    /// <summary>The feed's documents as rows. A quest without an English name or trader is left out.</summary>
    internal static IReadOnlyList<FeedQuest> Convert(
        JsonElement tasksRoot,
        JsonElement textsRoot,
        IReadOnlyDictionary<string, string> mapNames,
        IReadOnlyDictionary<string, string> traderNames,
        TarkovFeedItems feed,
        FeedItemMatcher matcher,
        DateTimeOffset updatedAt)
    {
        var texts = GetData(textsRoot);
        var tasks = GetData(tasksRoot).TryGetProperty("tasks", out var found) ? found : default;
        var quests = new List<FeedQuest>();
        foreach (var task in Enumerate(tasks))
        {
            if (task.ValueKind != JsonValueKind.Object
                || ReadString(task, "id") is not { Length: > 0 } id
                || ReadString(task, "name") is not { } nameKey
                || ReadText(texts, nameKey) is not { } name
                || ReadString(task, "trader") is not { } traderId
                || !traderNames.TryGetValue(traderId, out var trader))
            {
                continue;
            }

            var (rewards, related) = ReadRewards(task, feed, matcher);
            quests.Add(new FeedQuest
            {
                TaskId = id,
                Name = name,
                TraderName = trader,
                FactionName = ReadString(task, "factionName"),
                GameMode = ReadString(task, "gameMode"),
                MapName = ReadString(task, "map") is { } mapId && mapNames.TryGetValue(mapId, out var map) ? map : null,
                ObjectivesJson = JsonSerializer.Serialize(ReadObjectives(task, texts, mapNames)),
                RequirementsJson = JsonSerializer.Serialize(ReadRequirements(task)),
                RewardItemPageIdsJson = JsonSerializer.Serialize(rewards.Order()),
                RelatedItemPageIdsJson = JsonSerializer.Serialize(related.Order()),
                UpdatedAtUtc = updatedAt
            });
        }

        return quests;
    }

    private static List<object> ReadObjectives(
        JsonElement task,
        JsonElement texts,
        IReadOnlyDictionary<string, string> mapNames)
    {
        var result = new List<object>();
        if (!task.TryGetProperty("objectives", out var objectives) || objectives.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var objective in objectives.EnumerateArray())
        {
            if (ReadString(objective, "description") is not { } key || ReadText(texts, key) is not { } text)
            {
                continue;
            }

            var maps = new List<string>();
            if (objective.TryGetProperty("maps", out var mapIds) && mapIds.ValueKind == JsonValueKind.Array)
            {
                maps.AddRange(mapIds.EnumerateArray()
                    .Select(mapId => mapId.ValueKind == JsonValueKind.String ? mapId.GetString() : null)
                    .Where(mapId => mapId is not null && mapNames.ContainsKey(mapId))
                    .Select(mapId => mapNames[mapId!])
                    .Distinct());
            }

            result.Add(new
            {
                text,
                type = ReadString(objective, "type") ?? string.Empty,
                optional = objective.TryGetProperty("optional", out var optional) && optional.ValueKind == JsonValueKind.True,
                maps
            });
        }

        return result;
    }

    private static List<object> ReadRequirements(JsonElement task)
    {
        var result = new List<object>();
        if (!task.TryGetProperty("taskRequirements", out var requirements) || requirements.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var requirement in requirements.EnumerateArray())
        {
            if (ReadString(requirement, "task") is not { } taskId)
            {
                continue;
            }

            var statuses = requirement.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Array
                ? status.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                    .Select(value => value.GetString()!).ToArray()
                : [];
            result.Add(new { taskId, statuses });
        }

        return result;
    }

    /// <summary>
    /// What the quest gives when it is finished, and everything that has to do with a reward in any form. Presets
    /// are never matched to a catalog item (see <see cref="FeedItemMatcher"/>), so a preset reward counts only
    /// through the things it holds: the base weapon and its parts, or the rounds of an ammo box.
    /// </summary>
    private static (HashSet<long> Rewards, HashSet<long> Related) ReadRewards(
        JsonElement task,
        TarkovFeedItems feed,
        FeedItemMatcher matcher)
    {
        var rewards = new HashSet<long>();
        var related = new HashSet<long>();

        void Touch(string? feedId, HashSet<long>? asReward)
        {
            if (feedId is null || feed.Get(feedId) is not { } item)
            {
                return;
            }

            var isMoney = HasCategory(item.Json, MoneyCategoryId);
            if (!isMoney && matcher.PageIdFor(feedId) is { } pageId)
            {
                related.Add(pageId);
                asReward?.Add(pageId);
            }

            if (item.Json.TryGetProperty("containsItems", out var contained) && contained.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in contained.EnumerateArray())
                {
                    if (ReadString(part, "item") is { } partId && matcher.PageIdFor(partId) is { } partPage)
                    {
                        related.Add(partPage);
                    }
                }
            }
        }

        foreach (var section in new[] { "startRewards", "finishRewards", "failureOutcome" })
        {
            if (!task.TryGetProperty(section, out var reward) || reward.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (reward.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in items.EnumerateArray())
                {
                    Touch(ReadString(entry, "item"), section == "finishRewards" ? rewards : null);
                    if (entry.TryGetProperty("contains", out var contains) && contains.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var part in contains.EnumerateArray())
                        {
                            Touch(ReadString(part, "item"), null);
                        }
                    }
                }
            }

            if (reward.TryGetProperty("offerUnlock", out var offers) && offers.ValueKind == JsonValueKind.Array)
            {
                foreach (var offer in offers.EnumerateArray())
                {
                    Touch(ReadString(offer, "item"), null);
                    if (offer.TryGetProperty("contains", out var contains) && contains.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var part in contains.EnumerateArray())
                        {
                            Touch(ReadString(part, "item"), null);
                        }
                    }
                }
            }
        }

        return (rewards, related);
    }

    private static bool HasCategory(JsonElement item, string categoryId) =>
        item.TryGetProperty("categories", out var categories)
        && categories.ValueKind == JsonValueKind.Array
        && categories.EnumerateArray().Any(category =>
            category.ValueKind == JsonValueKind.String && category.GetString() == categoryId);

    private static IEnumerable<JsonElement> Enumerate(JsonElement collection) =>
        collection.ValueKind switch
        {
            JsonValueKind.Array => collection.EnumerateArray(),
            JsonValueKind.Object => collection.EnumerateObject().Select(property => property.Value),
            _ => []
        };

    private static JsonElement GetData(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("The Tarkov quest source response is missing the data object.");
        }

        return data;
    }

    /// <summary>The English text of a translation key, or null when there is none (or it is empty).</summary>
    private static string? ReadText(JsonElement texts, string key) =>
        texts.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(value.GetString())
            ? ItemNames.CollapseSpaces(value.GetString()!)
            : null;

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static Dictionary<string, string> ReadNames(JsonElement root, string suffix)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in GetData(root).EnumerateObject())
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

    private static async Task<JsonDocument> GetJsonAsync(
        HttpClient client,
        string endpoint,
        CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }
}
