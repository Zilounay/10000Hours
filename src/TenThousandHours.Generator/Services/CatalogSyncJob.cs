using TenThousandHours.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace TenThousandHours.Services;

public sealed class CatalogSyncJob(
    WikiChangeMonitor changeMonitor,
    WikiCatalogImporter catalogImporter,
    TarkovTraderPriceSyncClient traderPriceSyncClient,
    IDbContextFactory<CatalogDbContext> dbContextFactory,
    ILogger<CatalogSyncJob> logger)
{
    public Task ImportAsync(CancellationToken cancellationToken) =>
        catalogImporter.ImportInitialCatalogAsync(cancellationToken);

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
    }

    public Task SyncPricesAsync(CancellationToken cancellationToken) =>
        traderPriceSyncClient.SyncPricesAsync(cancellationToken);

    private async Task<bool> HasTrackedPagesAsync(CancellationToken cancellationToken)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await dbContext.WikiSourcePages.AnyAsync(cancellationToken);
    }
}
