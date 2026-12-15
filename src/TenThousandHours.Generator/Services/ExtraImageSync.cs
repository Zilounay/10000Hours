using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TenThousandHours.Data;
using TenThousandHours.Questions;

namespace TenThousandHours.Services;

public sealed record ExtraImageSyncResult(bool Skipped, int Items, int Unchanged, int Downloaded, int DownloadsFailed, long Bytes);

/// <summary>
/// Downloads the clean 512 px picture (<c>image512pxLink</c>, no background and no text) of every active item of the
/// types in <see cref="ItemNameTypes"/> as <c>{pageId}-clean.webp</c>, and records it in <c>ExtraImages</c> under the key
/// <c>clean:{pageId}</c>. A weapon uses the picture of its default preset. Same rules as the tiles: only what changed
/// is downloaded, a failed download keeps the old file and row (retried at the next sync), and an unavailable or empty
/// feed changes nothing.
/// </summary>
public sealed class ExtraImageSync(
    TarkovFeedSource feedSource,
    IDbContextFactory<CatalogDbContext> dbContextFactory,
    IHttpClientFactory httpClientFactory,
    ImageStore imageStore,
    ILogger<ExtraImageSync> logger)
{
    private const int DownloadConcurrency = 6;
    private const int SaveEvery = 200;

    public static string KeyFor(long pageId) => $"clean:{pageId}";

    public async Task<ExtraImageSyncResult> SyncAsync(CancellationToken cancellationToken)
    {
        TarkovFeedItems feed;
        try
        {
            feed = await feedSource.GetItemsAsync(cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "The Tarkov.dev feed is unavailable; the clean pictures stay as they are.");
            return new(true, 0, 0, 0, 0, 0);
        }

        if (feed.Count == 0)
        {
            logger.LogWarning("The Tarkov.dev feed is empty; the clean pictures stay as they are.");
            return new(true, 0, 0, 0, 0, 0);
        }

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await dbContext.CatalogItems.AsNoTracking().ToListAsync(cancellationToken);
        var types = (await dbContext.ItemStats
                .AsNoTracking()
                .Where(stat => stat.StatCategoryKey == "type" && stat.ContextKey == string.Empty)
                .Select(stat => new { stat.ItemPageId, Text = stat.OriginalValue ?? stat.TextValue })
                .ToListAsync(cancellationToken))
            .Where(stat => !string.IsNullOrWhiteSpace(stat.Text))
            .GroupBy(stat => stat.ItemPageId)
            .ToDictionary(group => group.Key, group => group.First().Text!.Trim());
        var matcher = FeedItemMatcher.Create(
            feed, rows.Select(row => new CatalogItemRef(row.PageId, row.GameItemId, row.Name, row.IsActive)));
        var stored = await dbContext.ExtraImages.ToDictionaryAsync(image => image.Key, cancellationToken);

        var items = 0;
        var unchanged = 0;
        var downloads = new List<Wanted>();
        foreach (var row in rows.Where(row => row.IsActive))
        {
            if (!types.TryGetValue(row.PageId, out var type) || !ItemNameTypes.IsAllowed(type, row.Name)
                || matcher.FeedItemFor(row.PageId) is not { } feedItem
                || CleanUrlFor(feedItem, feed) is not { } url)
            {
                continue;
            }

            items++;
            var key = KeyFor(row.PageId);
            if (stored.TryGetValue(key, out var current)
                && current.SourceUrl == url
                && current.StorageKey is not null
                && File.Exists(Path.Combine(imageStore.Directory, Path.GetFileName(current.StorageKey))))
            {
                unchanged++;
                continue;
            }

            downloads.Add(new Wanted(row.PageId, key, url));
        }

        Directory.CreateDirectory(imageStore.Directory);
        var downloaded = 0;
        var failed = 0;
        long bytes = 0;
        foreach (var chunk in downloads.Chunk(SaveEvery))
        {
            var results = await DownloadChunkAsync(chunk, cancellationToken);
            var stale = new List<(long PageId, string Keep)>();
            foreach (var (wanted, storageKey, size) in results)
            {
                if (storageKey is null)
                {
                    failed++;
                    continue;
                }

                if (!stored.TryGetValue(wanted.Key, out var image))
                {
                    image = new ExtraImage { Key = wanted.Key };
                    dbContext.ExtraImages.Add(image);
                    stored[wanted.Key] = image;
                }

                image.SourceUrl = wanted.Url;
                image.StorageKey = storageKey;
                image.UpdatedAtUtc = DateTimeOffset.UtcNow;
                stale.Add((wanted.PageId, Path.GetFileName(storageKey)));
                downloaded++;
                bytes += size;
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            foreach (var (pageId, keep) in stale)
            {
                DeleteStaleFiles(pageId, keep);
            }
        }

        var result = new ExtraImageSyncResult(false, items, unchanged, downloaded, failed, bytes);
        logger.LogInformation(
            "Clean pictures: {Items} items, {Unchanged} unchanged, {Downloaded} downloaded ({Megabytes:F1} MB), {Failed} failed.",
            items, unchanged, downloaded, bytes / 1048576.0, failed);
        return result;
    }

    /// <summary>The clean picture link of the feed item; a weapon uses its default preset's, which shows the default parts.</summary>
    private static string? CleanUrlFor(FeedItem item, TarkovFeedItems feed)
    {
        if (item.DefaultPresetId is not null && feed.Get(item.DefaultPresetId) is { } preset
            && ReadLink(preset.Json) is { } presetUrl)
        {
            return presetUrl;
        }

        return ReadLink(item.Json);
    }

    private static string? ReadLink(JsonElement json) =>
        json.TryGetProperty("image512pxLink", out var value) && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()
                : null;

    private async Task<List<(Wanted Wanted, string? StorageKey, long Size)>> DownloadChunkAsync(
        IReadOnlyCollection<Wanted> chunk,
        CancellationToken cancellationToken)
    {
        using var limit = new SemaphoreSlim(DownloadConcurrency);
        var tasks = chunk.Select(async wanted =>
        {
            await limit.WaitAsync(cancellationToken);
            try
            {
                var (storageKey, size) = await DownloadAsync(wanted, cancellationToken);
                return (wanted, storageKey, size);
            }
            finally
            {
                limit.Release();
            }
        });
        return (await Task.WhenAll(tasks)).ToList();
    }

    /// <summary>Downloads one picture. A failure (HTTP error, timeout, empty file) returns null and leaves the old file.</summary>
    private async Task<(string? StorageKey, long Size)> DownloadAsync(Wanted wanted, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, wanted.Url);
            using var response = await httpClientFactory.CreateClient("tarkov-assets").SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            if (bytes.Length == 0)
            {
                throw new InvalidDataException("The image is empty.");
            }

            var extension = ImageFileTypes.GetExtension(response.Content.Headers.ContentType?.MediaType, wanted.Url);
            var fileName = $"{wanted.PageId}-clean{extension}";
            var path = Path.Combine(imageStore.Directory, fileName);
            var temporary = path + ".tmp";
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
            File.Move(temporary, path, overwrite: true);
            return ($"images/{fileName}", bytes.Length);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not download the clean picture for page {PageId}.", wanted.PageId);
            return (null, 0);
        }
    }

    /// <summary>Deletes the other files of this clean picture (an older extension, a leftover .tmp). Called after saving.</summary>
    private void DeleteStaleFiles(long pageId, string keep)
    {
        foreach (var path in Directory.EnumerateFiles(imageStore.Directory, $"{pageId}-clean.*"))
        {
            if (string.Equals(Path.GetFileName(path), keep, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                File.Delete(path);
            }
            catch (IOException exception)
            {
                logger.LogWarning(exception, "Could not delete the old clean picture {File}.", Path.GetFileName(path));
            }
        }
    }

    private sealed record Wanted(long PageId, string Key, string Url);
}
