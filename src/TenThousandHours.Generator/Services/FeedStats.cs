using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TenThousandHours.Data;
using TenThousandHours.Questions;

namespace TenThousandHours.Services;

/// <summary>One value of the Tarkov.dev items feed that is stored as a stat.</summary>
/// <param name="FeedProperty">The path inside a feed item, with dots: <c>properties.capacity</c>. A number.</param>
/// <param name="StatKey">The stat key in the catalog.</param>
/// <param name="DisplayName">What the stat is called.</param>
/// <param name="ItemTypes">
/// The wiki item types (the <c>type</c> stat) that get it. A property can mean something else on other items: a
/// magazine's <c>capacity</c> is its rounds.
/// </param>
public sealed record FeedStatRule(
    string FeedProperty,
    string StatKey,
    string DisplayName,
    IReadOnlyCollection<string> ItemTypes);

/// <summary>
/// The table of feed values that become stats. To store another one (T26 supplies), add a row. The rows are marked
/// with a <see cref="FeedStatSync.ContextPrefix"/> context key, so a wiki import (which only replaces rows without a
/// context key) and the price sync (which only replaces its "trader:" rows) leave them alone.
/// </summary>
public static class FeedStatTable
{
    public static readonly IReadOnlyList<FeedStatRule> Rules =
    [
        new("properties.capacity", SlotCapacity.FeedStatKey, "slots inside", ItemTypes.SlotHolders)
    ];
}

/// <summary>Writes the feed values of <see cref="FeedStatTable"/> into the catalog.</summary>
public static class FeedStatSync
{
    /// <summary>Every stat row written here has a context key that starts with this.</summary>
    public const string ContextPrefix = "feed:";

    public static string ContextKeyFor(FeedStatRule rule) => ContextPrefix + rule.StatKey;

    /// <summary>
    /// Replaces the rows of each rule with what the feed says now: an item whose value is gone from the feed loses
    /// the stat. A rule that finds no value at all (the property is missing from the whole feed, or no item
    /// matches) changes nothing: that looks like a broken feed, not like a game without backpacks. Call it inside
    /// the caller's transaction; it saves the changes itself.
    /// </summary>
    /// <returns>The number of rows written.</returns>
    public static async Task<int> ApplyAsync(
        CatalogDbContext dbContext,
        TarkovFeedItems feed,
        FeedItemMatcher matcher,
        IReadOnlyList<FeedStatRule> rules,
        DateTimeOffset updatedAt,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var typesByPage = await dbContext.ItemStats
            .AsNoTracking()
            .Where(stat => stat.StatCategoryKey == "type" && stat.ContextKey == string.Empty)
            .Select(stat => new { stat.ItemPageId, stat.TextValue })
            .ToListAsync(cancellationToken);
        var types = typesByPage
            .Where(row => row.TextValue is not null)
            .GroupBy(row => row.ItemPageId)
            .ToDictionary(group => group.Key, group => ItemTypes.Normalize(group.First().TextValue!.Trim()));

        var written = 0;
        foreach (var rule in rules)
        {
            var allowed = rule.ItemTypes.Select(ItemTypes.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rows = new List<ItemStat>();
            foreach (var feedItem in feed.Items)
            {
                if (matcher.PageIdFor(feedItem.Id) is not { } pageId
                    || !types.TryGetValue(pageId, out var type)
                    || !allowed.Contains(type)
                    || !TryReadNumber(feedItem.Json, rule.FeedProperty, out var value))
                {
                    continue;
                }

                rows.Add(new ItemStat
                {
                    ItemPageId = pageId,
                    StatCategoryKey = rule.StatKey,
                    NumericValue = value,
                    ContextKey = ContextKeyFor(rule),
                    ContextJson = JsonSerializer.Serialize(new
                    {
                        source = "Tarkov.dev",
                        feedProperty = rule.FeedProperty,
                        feedItemId = feedItem.Id,
                        updatedAtUtc = updatedAt
                    }),
                    OriginalValue = value.ToString("0.####", CultureInfo.InvariantCulture)
                });
            }

            if (rows.Count == 0)
            {
                logger.LogWarning(
                    "The feed has no {Property} for any {Types}; the stored {Stat} values are kept.",
                    rule.FeedProperty, string.Join("/", rule.ItemTypes), rule.StatKey);
                continue;
            }

            var category = await dbContext.StatCategories.FindAsync([rule.StatKey], cancellationToken);
            if (category is null)
            {
                category = new StatCategory { Key = rule.StatKey, AliasesJson = "[]" };
                dbContext.StatCategories.Add(category);
            }

            category.DisplayName = rule.DisplayName;
            category.ValueKind = "number";
            category.CanonicalUnit = null;
            category.ComparisonMode = "numeric";

            var contextKey = ContextKeyFor(rule);
            await dbContext.SaveChangesAsync(cancellationToken);
            await dbContext.ItemStats
                .Where(stat => stat.StatCategoryKey == rule.StatKey && stat.ContextKey == contextKey)
                .ExecuteDeleteAsync(cancellationToken);
            dbContext.ItemStats.AddRange(rows);
            await dbContext.SaveChangesAsync(cancellationToken);
            written += rows.Count;
            logger.LogInformation(
                "Stored {Count} feed values of {Property} as {Stat}.", rows.Count, rule.FeedProperty, rule.StatKey);
        }

        return written;
    }

    private static bool TryReadNumber(JsonElement json, string path, out double value)
    {
        value = 0;
        var current = json;
        foreach (var part in path.Split('.'))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out current))
            {
                return false;
            }
        }

        return current.ValueKind == JsonValueKind.Number
            && current.TryGetDouble(out value)
            && double.IsFinite(value)
            && value > 0;
    }
}
