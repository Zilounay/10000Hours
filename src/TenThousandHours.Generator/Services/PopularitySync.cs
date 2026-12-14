using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TenThousandHours.Data;
using TenThousandHours.Questions;

namespace TenThousandHours.Services;

/// <summary>
/// Stores how well known every item is (<see cref="CatalogItem.PopularityTier"/>), from the Tarkov.dev items, tasks,
/// barters, crafts and hideout feeds. Anything that goes wrong throws before a tier is changed, so the stored tiers stay.
/// </summary>
public sealed class PopularitySync(
    TarkovFeedSource feedSource,
    IDbContextFactory<CatalogDbContext> dbContextFactory,
    PopularityOverrides overrides,
    QuizQuestionGenerator questionGenerator,
    ILogger<PopularitySync> logger)
{
    /// <summary>
    /// With fewer items on offer the flea market is empty, closed or not scanned, as after a wipe. The tiers would then
    /// move for no reason.
    /// </summary>
    private const double MinShareWithOffers = 0.3;

    public async Task SyncAsync(CancellationToken cancellationToken)
    {
        var itemsTask = feedSource.GetItemsAsync(cancellationToken);
        var tasksTask = feedSource.GetDocumentAsync(TarkovQuestSyncClient.TasksEndpoint, cancellationToken);
        var bartersTask = feedSource.GetDocumentAsync("regular/barters", cancellationToken);
        var craftsTask = feedSource.GetDocumentAsync("regular/crafts", cancellationToken);
        var hideoutTask = feedSource.GetDocumentAsync("regular/hideout", cancellationToken);
        await Task.WhenAll(itemsTask, tasksTask, bartersTask, craftsTask, hideoutTask);

        var feed = await itemsTask;
        var usage = FeedUsage.Create(
            feed,
            (await tasksTask).RootElement,
            (await bartersTask).RootElement,
            (await craftsTask).RootElement,
            (await hideoutTask).RootElement);

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var items = await dbContext.CatalogItems.ToListAsync(cancellationToken);
        var types = (await dbContext.ItemStats
                .AsNoTracking()
                .Where(stat => stat.StatCategoryKey == "type")
                .OrderBy(stat => stat.ContextKey)
                .Select(stat => new { stat.ItemPageId, Text = stat.OriginalValue ?? stat.TextValue })
                .ToListAsync(cancellationToken))
            .Where(stat => !string.IsNullOrWhiteSpace(stat.Text))
            .GroupBy(stat => stat.ItemPageId)
            .ToDictionary(group => group.Key, group => ItemTypes.Normalize(group.First().Text!.Trim()));
        var matcher = FeedItemMatcher.Create(
            feed, items.Select(item => new CatalogItemRef(item.PageId, item.GameItemId, item.Name, item.IsActive)));

        var inputs = items
            .Where(item => item.IsActive
                && types.TryGetValue(item.PageId, out var type)
                && !PageSkipRules.IsNeverUsedType(type))
            .Select(item => CreateInput(item, types[item.PageId], matcher.FeedItemFor(item.PageId), usage))
            .ToArray();
        var matched = inputs.Count(input => input.InFeed);
        var offered = inputs.Count(input => input.FleaOffers > 0);
        if (matched == 0 || offered < matched * MinShareWithOffers)
        {
            throw new InvalidDataException(
                $"Only {offered} of {matched} items have flea market offers in the feed, too few to judge them.");
        }

        var results = PopularityRanking.Rank(inputs, overrides);
        var changed = 0;
        foreach (var item in items.Where(item => item.IsActive))
        {
            PopularityResult? result = results.TryGetValue(item.PageId, out var found) ? found : null;
            if (item.PopularityTier is not null && item.PopularityTier != result?.Tier)
            {
                changed++;
            }

            item.PopularityTier = result?.Tier;
            item.PopularityScore = result?.Score;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        questionGenerator.RefreshCatalog();

        foreach (var unused in overrides.FindUnused(inputs.Select(input => input.Name).ToArray()))
        {
            logger.LogWarning(
                "\"{Override}\" in {File} matches no item (renamed, removed or never used).", unused, PopularityOverrides.FileName);
        }

        logger.LogInformation(
            "Judged how well known {Total} items are: {Known} known, {Familiar} familiar, {Obscure} obscure; {Changed} changed.",
            results.Count,
            results.Values.Count(result => result.Tier == PopularityTier.Known),
            results.Values.Count(result => result.Tier == PopularityTier.Familiar),
            results.Values.Count(result => result.Tier == PopularityTier.Obscure),
            changed);
    }

    private static PopularityInput CreateInput(CatalogItem item, string type, FeedItem? feedItem, FeedUsage usage) =>
        new(
            item.PageId,
            item.Name,
            type,
            feedItem is not null,
            feedItem is not null
                && feedItem.Json.TryGetProperty("lastOfferCount", out var offers)
                && offers.ValueKind == JsonValueKind.Number
                    ? offers.GetDouble()
                    : null,
            feedItem is not null
                && feedItem.Json.TryGetProperty("buyFromTrader", out var trades)
                && trades.ValueKind == JsonValueKind.Array
                && trades.GetArrayLength() > 0,
            feedItem is null ? ItemUses.None : usage.For(feedItem.Id),
            item.PopularityTier);
}
