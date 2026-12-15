using TenThousandHours.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace TenThousandHours.Services;

public sealed class CatalogSyncJob(
    WikiChangeMonitor changeMonitor,
    WikiCatalogImporter catalogImporter,
    TarkovTraderPriceSyncClient traderPriceSyncClient,
    TarkovQuestSyncClient questSyncClient,
    TarkovGameDataSyncClient gameDataSyncClient,
    PopularitySync popularitySync,
    ItemImageSync imageSync,
    ExtraImageSync extraImageSync,
    IDbContextFactory<CatalogDbContext> dbContextFactory,
    ILogger<CatalogSyncJob> logger)
{
    public async Task ImportAsync(CancellationToken cancellationToken)
    {
        await catalogImporter.ImportInitialCatalogAsync(cancellationToken);
        await SyncQuestsAsync(cancellationToken);
        await SyncGameDataAsync(cancellationToken);
        await SyncPopularityAsync(cancellationToken);
        await SyncAllImagesAsync(cancellationToken);
    }

    public async Task SyncAsync(CancellationToken cancellationToken)
    {
        if (!await HasTrackedPagesAsync(cancellationToken))
        {
            logger.LogInformation("The catalog database is empty, so running the full import instead of a sync.");
            await ImportAsync(cancellationToken);
            return;
        }

        await changeMonitor.CheckForChangesAsync(cancellationToken);
        await catalogImporter.ProcessPendingPagesAsync(cancellationToken);
        await catalogImporter.DiscoverAndImportNewPagesAsync(cancellationToken);
        await traderPriceSyncClient.SyncPricesAsync(cancellationToken);
        await SyncQuestsAsync(cancellationToken);
        await SyncGameDataAsync(cancellationToken);
        await SyncPopularityAsync(cancellationToken);
        await SyncAllImagesAsync(cancellationToken);
        HttpRequestCounter.Log(logger);
    }

    /// <summary>The tiles first, then the clean pictures. A failure of the clean pictures never stops the sync.</summary>
    private async Task SyncAllImagesAsync(CancellationToken cancellationToken)
    {
        await imageSync.SyncAsync(cancellationToken);
        await TryAsync(
            async token => await extraImageSync.SyncAsync(token),
            "The clean item pictures could not be synchronized; the stored ones stay as they are.", logger, cancellationToken);
    }

    /// <summary>Re-evaluates the item images only (tiles, icons, renders), without reading the wiki change feed.</summary>
    public async Task SyncImagesAsync(CancellationToken cancellationToken)
    {
        await SyncAllImagesAsync(cancellationToken);
        HttpRequestCounter.Log(logger);
    }

    private Task SyncQuestsAsync(CancellationToken cancellationToken) =>
        TrySyncQuestsAsync(questSyncClient.SyncQuestsAsync, logger, cancellationToken);

    /// <summary>
    /// The quest feed is a separate download: when it fails, a warning is logged, the stored quests stay, and prices,
    /// images and everything else still sync.
    /// </summary>
    internal static Task TrySyncQuestsAsync(
        Func<CancellationToken, Task> sync,
        ILogger logger,
        CancellationToken cancellationToken) =>
        TryAsync(sync, "The quest feed could not be synchronized; the stored quests stay as they are.", logger, cancellationToken);

    private Task SyncGameDataAsync(CancellationToken cancellationToken) =>
        TrySyncGameDataAsync(gameDataSyncClient.SyncAsync, logger, cancellationToken);

    /// <summary>
    /// The hideout, craft, barter and trader feeds are separate downloads: when one fails, a warning is logged and the
    /// stored rows stay, and everything else still syncs.
    /// </summary>
    internal static Task TrySyncGameDataAsync(
        Func<CancellationToken, Task> sync,
        ILogger logger,
        CancellationToken cancellationToken) =>
        TryAsync(sync, "The hideout, craft, barter and trader feeds could not be synchronized; the stored rows stay as they are.", logger, cancellationToken);

    private Task SyncPopularityAsync(CancellationToken cancellationToken) =>
        TrySyncPopularityAsync(popularitySync.SyncAsync, logger, cancellationToken);

    /// <summary>The same for the popularity tiers: a failed or empty feed keeps the stored ones.</summary>
    internal static Task TrySyncPopularityAsync(
        Func<CancellationToken, Task> sync,
        ILogger logger,
        CancellationToken cancellationToken) =>
        TryAsync(sync, "The popularity tiers could not be synchronized; the stored ones stay as they are.", logger, cancellationToken);

    // An HTTP timeout is an OperationCanceledException too, so this asks the token and not the exception type.
    private static async Task TryAsync(
        Func<CancellationToken, Task> sync,
        string warning,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            await sync(cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "{Warning}", warning);
        }
    }

    /// <summary>Refreshes the quests only. Unlike in a sync, a failure is an error here: it is all this command does.</summary>
    public Task SyncQuestsOnlyAsync(CancellationToken cancellationToken) =>
        questSyncClient.SyncQuestsAsync(cancellationToken);

    /// <summary>Refreshes the hideout, craft, barter and trader data only. A failure is an error here, as for the quests.</summary>
    public Task SyncGameDataOnlyAsync(CancellationToken cancellationToken) =>
        gameDataSyncClient.SyncAsync(cancellationToken);

    /// <summary>Refreshes the popularity tiers only, for example after a change of popularity-overrides.json.</summary>
    public Task SyncPopularityOnlyAsync(CancellationToken cancellationToken) =>
        popularitySync.SyncAsync(cancellationToken);

    public Task SyncPricesAsync(CancellationToken cancellationToken) =>
        traderPriceSyncClient.SyncPricesAsync(cancellationToken);

    private async Task<bool> HasTrackedPagesAsync(CancellationToken cancellationToken)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await dbContext.WikiSourcePages.AnyAsync(cancellationToken);
    }
}
