using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TenThousandHours.Data;
using TenThousandHours.Questions;

namespace TenThousandHours.Services;

/// <summary>How a feed value is stored.</summary>
public enum FeedValueKind
{
    /// <summary>A number, stored as the stat's numeric value.</summary>
    Number,

    /// <summary>
    /// A list (<c>cures</c>, <c>stimEffects</c>), stored as its JSON text. An empty list is a value: it says "nothing".
    /// </summary>
    Json
}

/// <summary>One value of the Tarkov.dev items feed that is stored as a stat.</summary>
/// <param name="FeedProperty">The path inside a feed item, with dots: <c>properties.capacity</c>.</param>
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
    IReadOnlyCollection<string> ItemTypes)
{
    public FeedValueKind Kind { get; init; } = FeedValueKind.Number;

    /// <summary>
    /// A 0 is a real value (the energy of a bottle of water), not "not applicable" (the fragments of a smoke
    /// grenade). Without it a 0 is left out, as it always was.
    /// </summary>
    public bool AllowZero { get; init; }

    /// <summary>A negative number is a real value (a cost). Without it only numbers above 0 are stored.</summary>
    public bool AllowNegative { get; init; }
}

/// <summary>
/// The table of feed values that become stats. To store another one, add a row. The rows are marked
/// with a <see cref="FeedStatSync.ContextPrefix"/> context key, so a wiki import (which only replaces rows without a
/// context key) and the price sync (which only replaces its "trader:" rows) leave them alone.
/// </summary>
public static class FeedStatTable
{
    public static readonly IReadOnlyList<FeedStatRule> Rules =
    [
        new("properties.capacity", SlotCapacity.FeedStatKey, "slots inside", ItemTypes.SlotHolders),

        // Meds, food and grenades (T26). Each was checked against the wiki text of a few items.
        new("properties.hitpoints", SupplyStats.MedkitHp, "total HP", [ItemTypes.Medkit]),
        new("properties.maxHealPerUse", SupplyStats.MedkitMaxHeal, "max heal per use", [ItemTypes.Medkit]),
        new("properties.hpCostLightBleeding", SupplyStats.HpCostLightBleed, "HP cost for a light bleed", [ItemTypes.Medkit]),
        new("properties.hpCostHeavyBleeding", SupplyStats.HpCostHeavyBleed, "HP cost for a heavy bleed", [ItemTypes.Medkit]),
        new("properties.cures", SupplyStats.Cures, "what it cures", ItemTypes.Meds) { Kind = FeedValueKind.Json },
        new("properties.uses", SupplyStats.Uses, "uses", [ItemTypes.InjuryTreatment, .. ItemTypes.Painkillers]),
        // 0 and negative: the price of a painkiller is energy or water.
        new("properties.energyImpact", SupplyStats.PainkillerEnergy, "energy change", ItemTypes.Painkillers)
            { AllowZero = true, AllowNegative = true },
        new("properties.hydrationImpact", SupplyStats.PainkillerHydration, "hydration change", ItemTypes.Painkillers)
            { AllowZero = true, AllowNegative = true },
        new("properties.stimEffects", SupplyStats.StimEffects, "effects", [ItemTypes.Injector])
            { Kind = FeedValueKind.Json },
        // A bottle of water gives no energy (0), a can of mayo costs water (negative).
        new("properties.energy", SupplyStats.FoodEnergy, "energy", ItemTypes.Provisions)
            { AllowZero = true, AllowNegative = true },
        new("properties.hydration", SupplyStats.FoodHydration, "hydration", ItemTypes.Provisions)
            { AllowZero = true, AllowNegative = true },
        // Smoke and stun grenades have 0 fragments and no explosion radius: "not applicable", so left out.
        new("properties.fragments", SupplyStats.Fragments, "fragments", ItemTypes.Grenades),
        new("properties.maxExplosionDistance", SupplyStats.ExplosionRadius, "explosion radius", ItemTypes.Grenades)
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
                    || !allowed.Contains(type))
                {
                    continue;
                }

                double value = 0;
                string? json = null;
                if (rule.Kind == FeedValueKind.Json
                    ? !TryReadJson(feedItem.Json, rule.FeedProperty, out json)
                    : !TryReadNumber(feedItem.Json, rule.FeedProperty, rule, out value))
                {
                    continue;
                }

                rows.Add(new ItemStat
                {
                    ItemPageId = pageId,
                    StatCategoryKey = rule.StatKey,
                    NumericValue = json is null ? value : null,
                    TextValue = json,
                    ContextKey = ContextKeyFor(rule),
                    ContextJson = JsonSerializer.Serialize(new
                    {
                        source = "Tarkov.dev",
                        feedProperty = rule.FeedProperty,
                        feedItemId = feedItem.Id,
                        updatedAtUtc = updatedAt
                    }),
                    OriginalValue = json ?? value.ToString("0.####", CultureInfo.InvariantCulture)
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
            category.ValueKind = rule.Kind == FeedValueKind.Json ? "json" : "number";
            category.CanonicalUnit = null;
            category.ComparisonMode = rule.Kind == FeedValueKind.Json ? "none" : "numeric";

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

    private static bool TryFind(JsonElement json, string path, out JsonElement found)
    {
        found = json;
        foreach (var part in path.Split('.'))
        {
            if (found.ValueKind != JsonValueKind.Object || !found.TryGetProperty(part, out found))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryReadNumber(JsonElement json, string path, FeedStatRule rule, out double value)
    {
        value = 0;
        return TryFind(json, path, out var current)
            && current.ValueKind == JsonValueKind.Number
            && current.TryGetDouble(out value)
            && double.IsFinite(value)
            && (value > 0 || (value == 0 && rule.AllowZero) || (value < 0 && rule.AllowNegative));
    }

    /// <summary>A list is a value even when it is empty. A missing or null property is not.</summary>
    private static bool TryReadJson(JsonElement json, string path, out string? text)
    {
        text = null;
        if (!TryFind(json, path, out var current) || current.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        text = current.GetRawText();
        return true;
    }
}
