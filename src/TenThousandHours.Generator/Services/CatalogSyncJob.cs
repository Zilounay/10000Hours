using TenThousandHours.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace TenThousandHours.Services;

public sealed class CatalogSyncJob(
    WikiChangeMonitor changeMonitor,
    WikiCatalogImporter catalogImporter,
    TarkovTraderPriceSyncClient traderPriceSyncClient,
    ItemImageSync imageSync,
    IDbContextFactory<CatalogDbContext> dbContextFactory,
    ILogger<CatalogSyncJob> logger)
{
    public async Task ImportAsync(CancellationToken cancellationToken)
    {
        await catalogImporter.ImportInitialCatalogAsync(cancellationToken);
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
        await imageSync.SyncAsync(cancellationToken);
        HttpRequestCounter.Log(logger);
    }

    /// <summary>Re-evaluates the item images only (tiles, icons, renders), without reading the wiki change feed.</summary>
    public async Task SyncImagesAsync(CancellationToken cancellationToken)
    {
        await imageSync.SyncAsync(cancellationToken);
        HttpRequestCounter.Log(logger);
    }

    public Task SyncPricesAsync(CancellationToken cancellationToken) =>
        traderPriceSyncClient.SyncPricesAsync(cancellationToken);

    private async Task<bool> HasTrackedPagesAsync(CancellationToken cancellationToken)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await dbContext.WikiSourcePages.AnyAsync(cancellationToken);
    }
}
