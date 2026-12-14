using TenThousandHours.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace TenThousandHours.Services;

public sealed class WikiChangeMonitor(
    IDbContextFactory<CatalogDbContext> dbContextFactory,
    WikiRecentChangesClient recentChangesClient,
    ILogger<WikiChangeMonitor> logger)
{
    private const string SyncStateKey = "tarkov-wiki-recent-changes";

    public async Task CheckForChangesAsync(CancellationToken cancellationToken)
    {
        var scanStartedAtUtc = DateTimeOffset.UtcNow;

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var sourcePages = await dbContext.WikiSourcePages
            .ToDictionaryAsync(page => page.PageId, cancellationToken);
        var skipRecords = await dbContext.WikiSkippedPages
            .ToDictionaryAsync(skip => skip.PageId, cancellationToken);
        var syncState = await dbContext.WikiSyncStates
            .SingleOrDefaultAsync(state => state.Key == SyncStateKey, cancellationToken);

        if (sourcePages.Count == 0 && skipRecords.Count == 0)
        {
            SaveSuccessfulRun(syncState, scanStartedAtUtc, dbContext);
            await dbContext.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Wiki change scan skipped because no source pages are tracked yet.");
            return;
        }

        var startAtUtc = syncState?.LastSuccessfulRunAtUtc?.AddMinutes(-2)
            ?? scanStartedAtUtc.AddDays(-1);
        var changes = await recentChangesClient.GetChangesAsync(
            startAtUtc,
            scanStartedAtUtc,
            cancellationToken);

        var updatedPageIds = new HashSet<long>();
        var releasedSkipCount = 0;
        foreach (var change in changes)
        {
            skipRecords.TryGetValue(change.PageId, out var skipRecord);
            if (!sourcePages.TryGetValue(change.PageId, out var sourcePage))
            {
                // A skipped page that was edited is offered to the importer again by the next discovery.
                if (skipRecord is not null && change.RevisionId > skipRecord.RevisionId)
                {
                    dbContext.WikiSkippedPages.Remove(skipRecord);
                    skipRecords.Remove(change.PageId);
                    releasedSkipCount++;
                }

                continue;
            }

            // A tracked page that was skipped at some revision is not refreshed again for that revision.
            var lastKnownRevisionId = Math.Max(
                sourcePage.PendingRevisionId ?? sourcePage.ImportedRevisionId,
                skipRecord?.RevisionId ?? 0);
            if (change.RevisionId <= lastKnownRevisionId)
            {
                continue;
            }

            sourcePage.PendingRevisionId = change.RevisionId;
            sourcePage.PendingRevisionAtUtc = change.Timestamp;
            sourcePage.Title = change.Title;
            sourcePage.NamespaceId = change.NamespaceId;
            updatedPageIds.Add(change.PageId);
        }

        SaveSuccessfulRun(syncState, scanStartedAtUtc, dbContext);
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Wiki change scan checked {ChangeCount} recent edits, marked {UpdatedPageCount} tracked pages for refresh and released {ReleasedSkipCount} skipped pages. Page contents were not fetched.",
            changes.Count,
            updatedPageIds.Count,
            releasedSkipCount);
    }

    private static void SaveSuccessfulRun(
        WikiSyncState? state,
        DateTimeOffset completedAtUtc,
        CatalogDbContext dbContext)
    {
        if (state is null)
        {
            dbContext.WikiSyncStates.Add(new WikiSyncState
            {
                Key = SyncStateKey,
                LastSuccessfulRunAtUtc = completedAtUtc
            });
        }
        else
        {
            state.LastSuccessfulRunAtUtc = completedAtUtc;
        }
    }
}
