using System.Text.Json;

namespace TenThousandHours.Services;

/// <summary>Where the game uses an item, counted over the Tarkov.dev feeds.</summary>
/// <param name="Quests">
/// Quests that ask for the item or give it. "Any of 40 weapons" counts as 1/40 for each: such a list says little.
/// </param>
public sealed record ItemUses(double Quests, int Barters, int Crafts, int HideoutLevels, int Presets)
{
    public static readonly ItemUses None = new(0, 0, 0, 0, 0);

    public double Total => Quests + Barters + Crafts + HideoutLevels;
}

/// <summary>
/// Counts per feed item ID the quests, barters, crafts and hideout levels that use it, and the weapon presets it is in.
/// A preset counts for its base weapon, and an ammo box for its rounds.
/// </summary>
public sealed class FeedUsage
{
    private static readonly string[] ObjectiveItemFields =
        ["items", "item", "markerItem", "useAny", "usingWeapon", "usingWeaponMods", "wearing", "containsAll"];

    private readonly TarkovFeedItems _feed;
    private readonly Dictionary<string, ItemUses> _uses = new(StringComparer.OrdinalIgnoreCase);

    private FeedUsage(TarkovFeedItems feed) => _feed = feed;

    public ItemUses For(string feedItemId) => _uses.GetValueOrDefault(feedItemId, ItemUses.None);

    /// <param name="feed">The items.</param>
    /// <param name="tasks">The whole <c>regular/tasks</c> document; the same for the other three.</param>
    /// <exception cref="InvalidDataException">A document is empty or has another shape.</exception>
    public static FeedUsage Create(
        TarkovFeedItems feed,
        JsonElement tasks,
        JsonElement barters,
        JsonElement crafts,
        JsonElement hideout)
    {
        var usage = new FeedUsage(feed);
        usage.CountQuests(ReadEntries(tasks, "tasks"));
        usage.CountTrades(ReadEntries(barters, "barters"), "offeredItem", uses => uses with { Barters = uses.Barters + 1 });
        usage.CountTrades(ReadEntries(crafts, "crafts"), "productItem", uses => uses with { Crafts = uses.Crafts + 1 });
        usage.CountHideout(ReadEntries(hideout, "hideout"));
        usage.CountPresets();
        return usage;
    }

    private void CountQuests(IEnumerable<JsonElement> quests)
    {
        foreach (var quest in quests)
        {
            // One quest counts once for an item, however many of its objectives name it.
            var shares = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            void Add(IReadOnlyCollection<string> feedIds)
            {
                foreach (var id in feedIds)
                {
                    shares[id] = Math.Max(shares.GetValueOrDefault(id), 1.0 / feedIds.Count);
                }
            }

            foreach (var objective in Children(quest, "objectives"))
            {
                foreach (var field in ObjectiveItemFields)
                {
                    if (objective.ValueKind == JsonValueKind.Object && objective.TryGetProperty(field, out var items))
                    {
                        Add(ReadItemIds(items).SelectMany(Resolve).ToHashSet(StringComparer.OrdinalIgnoreCase));
                    }
                }
            }

            foreach (var section in new[] { "startRewards", "finishRewards" })
            {
                if (quest.TryGetProperty(section, out var rewards))
                {
                    foreach (var reward in Children(rewards, "items").SelectMany(ReadItemIds).SelectMany(Resolve))
                    {
                        Add([reward]);
                    }
                }
            }

            foreach (var (id, share) in shares)
            {
                Update(id, uses => uses with { Quests = uses.Quests + share });
            }
        }
    }

    private void CountTrades(IEnumerable<JsonElement> trades, string productField, Func<ItemUses, ItemUses> count)
    {
        foreach (var trade in trades)
        {
            var ids = Children(trade, "requiredItems").SelectMany(ReadItemIds);
            if (trade.TryGetProperty(productField, out var product))
            {
                ids = ids.Concat(ReadItemIds(product));
            }

            foreach (var id in ids.SelectMany(Resolve).ToHashSet(StringComparer.OrdinalIgnoreCase))
            {
                Update(id, count);
            }
        }
    }

    private void CountHideout(IEnumerable<JsonElement> stations)
    {
        foreach (var level in stations.SelectMany(station => Children(station, "levels")))
        {
            foreach (var id in Children(level, "itemRequirements")
                .SelectMany(ReadItemIds)
                .SelectMany(Resolve)
                .ToHashSet(StringComparer.OrdinalIgnoreCase))
            {
                Update(id, uses => uses with { HideoutLevels = uses.HideoutLevels + 1 });
            }
        }
    }

    private void CountPresets()
    {
        foreach (var preset in _feed.Items.Where(item => item.IsPreset))
        {
            var ids = Children(preset.Json, "containsItems")
                .SelectMany(ReadItemIds)
                .Append(BaseItemOf(preset))
                .OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var id in ids)
            {
                Update(id, uses => uses with { Presets = uses.Presets + 1 });
            }
        }
    }

    private void Update(string feedId, Func<ItemUses, ItemUses> change) => _uses[feedId] = change(For(feedId));

    /// <summary>The item itself, the base weapon of a preset, or the rounds in an ammo box.</summary>
    private IEnumerable<string> Resolve(string feedId)
    {
        if (_feed.Get(feedId) is not { } item)
        {
            return [];
        }

        if (item.IsPreset)
        {
            return BaseItemOf(item) is { } baseItem ? [baseItem] : [];
        }

        return HasType(item.Json, "ammoBox")
            ? Children(item.Json, "containsItems").SelectMany(ReadItemIds).Append(feedId)
            : [feedId];
    }

    private static string? BaseItemOf(FeedItem preset) =>
        preset.Json.TryGetProperty("properties", out var properties)
        && properties.ValueKind == JsonValueKind.Object
        && properties.TryGetProperty("baseItem", out var baseItem)
        && baseItem.ValueKind == JsonValueKind.String
            ? baseItem.GetString()
            : null;

    private static bool HasType(JsonElement item, string type) =>
        Children(item, "types").Any(value => value.ValueKind == JsonValueKind.String && value.GetString() == type);

    /// <summary>The IDs in an "id", a { "item": "id" } or any nested list of them.</summary>
    private static IEnumerable<string> ReadItemIds(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Array => element.EnumerateArray().SelectMany(ReadItemIds),
        JsonValueKind.Object when element.TryGetProperty("item", out var item) => ReadItemIds(item),
        _ => []
    };

    private static IEnumerable<JsonElement> Children(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var list)
        && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray()
            : [];

    /// <summary>The entries of a feed document: <c>data</c> (or <c>data.{name}</c>) as a list or as an object by ID.</summary>
    private static List<JsonElement> ReadEntries(JsonElement root, string name)
    {
        var data = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var found) ? found : default;
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var named))
        {
            data = named;
        }

        IEnumerable<JsonElement> all = data.ValueKind switch
        {
            JsonValueKind.Array => data.EnumerateArray(),
            JsonValueKind.Object => data.EnumerateObject().Select(property => property.Value),
            _ => []
        };
        var entries = all.Where(entry => entry.ValueKind == JsonValueKind.Object).ToList();
        return entries.Count > 0
            ? entries
            : throw new InvalidDataException($"The Tarkov {name} feed is empty or has an unknown format.");
    }
}
