using TenThousandHours.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace TenThousandHours.Services;

public sealed class CatalogSyncJob(
    WikiChangeMonitor changeMonitor,
    WikiCatalogImporter catalogImporter,
    TarkovTraderPriceSyncClient traderPriceSyncClient,
    TarkovQuestSyncClient questSyncClient,
    ItemImageSync imageSync,
    IDbContextFactory<CatalogDbContext> dbContextFactory,
    ILogger<CatalogSyncJob> logger)
{
    public async Task ImportAsync(CancellationToken cancellationToken)
    {
        await catalogImporter.ImportInitialCatalogAsync(cancellationToken);
        await SyncQuestsAsync(cancellationToken);
        await imageSync.SyncAsync(cancellationToken);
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
        await imageSync.SyncAsync(cancellationToken);
        HttpRequestCounter.Log(logger);
    }

    /// <summary>Re-evaluates the item images only (tiles, icons, renders), without reading the wiki change feed.</summary>
    public async Task SyncImagesAsync(CancellationToken cancellationToken)
    {
        await imageSync.SyncAsync(cancellationToken);
        HttpRequestCounter.Log(logger);
    }

    private Task SyncQuestsAsync(CancellationToken cancellationToken) =>
        TrySyncQuestsAsync(questSyncClient.SyncQuestsAsync, logger, cancellationToken);

    /// <summary>
    /// The quest feed is a separate download: when it fails, a warning is logged, the stored quests stay, and prices,
    /// images and everything else still sync.
    /// </summary>
    internal static async Task TrySyncQuestsAsync(
        Func<CancellationToken, Task> sync,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            await sync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "The quest feed could not be synchronized; the stored quests stay as they are.");
        }
    }

    /// <summary>Refreshes the quests only. Unlike in a sync, a failure is an error here: it is all this command does.</summary>
    public Task SyncQuestsOnlyAsync(CancellationToken cancellationToken) =>
        questSyncClient.SyncQuestsAsync(cancellationToken);

    public Task SyncPricesAsync(CancellationToken cancellationToken) =>
        traderPriceSyncClient.SyncPricesAsync(cancellationToken);

    private async Task<bool> HasTrackedPagesAsync(CancellationToken cancellationToken)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await dbContext.WikiSourcePages.AnyAsync(cancellationToken);
    }
}
