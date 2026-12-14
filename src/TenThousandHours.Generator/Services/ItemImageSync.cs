using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TenThousandHours.Data;
using TenThousandHours.Questions;

namespace TenThousandHours.Services;

/// <summary>Where the item images are stored on disk.</summary>
public sealed record ImageStore(string Directory);

public sealed record ImageSyncResult(
    bool Skipped,
    int Items,
    int Unchanged,
    int Downloaded,
    int DownloadsFailed,
    int Cleared,
    int PagesRead,
    int PageRequests,
    int ImageInfoRequests,
    IReadOnlyDictionary<string, int> CountBySource);

/// <summary>
/// Chooses and downloads the in-game icon of every item. First match wins:
/// <list type="number">
/// <item><c>tile</c>: the Tarkov.dev inventory tile (<c>gridImageLink</c>) of the item.</item>
/// <item><c>preset-tile</c>: for weapons, the tile of the default preset, which shows the default parts.</item>
/// <item><c>icon</c>: the wiki infobox <c>icon</c> (for weapons: the hidden unnamed parameter).</item>
/// <item><c>image</c>: the wiki infobox <c>image</c> (the 3D render).</item>
/// <item>Otherwise no image. The wiki's automatic <c>pageimages</c> guess is never used.</item>
/// </list>
/// Every sync compares the wanted source with what is stored. Nothing is downloaded when they agree and the file is
/// there. A failed download keeps the old file and URL. A missing or empty feed changes nothing, and an item that has
/// a tile never falls back to the wiki. An item without a picture whose tile link is dead uses the wiki until it works.
/// </summary>
public sealed class ItemImageSync(
    TarkovFeedSource feedSource,
    WikiCatalogApiClient apiClient,
    IDbContextFactory<CatalogDbContext> dbContextFactory,
    QuizQuestionGenerator questionGenerator,
    IHttpClientFactory httpClientFactory,
    ImageStore imageStore,
    ILogger<ItemImageSync> logger)
{
    public const string Tile = "tile";
    public const string PresetTile = "preset-tile";
    public const string Icon = "icon";
    public const string Image = "image";

    private const int PageBatchSize = 50;
    private const int DownloadConcurrency = 6;
    private const int SaveEvery = 200;

    public async Task<ImageSyncResult> SyncAsync(CancellationToken cancellationToken)
    {
        TarkovFeedItems feed;
        try
        {
            feed = await feedSource.GetItemsAsync(cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "The Tarkov.dev feed is unavailable; the item images stay as they are.");
            return Skipped();
        }

        if (feed.Count == 0)
        {
            logger.LogWarning("The Tarkov.dev feed is empty; the item images stay as they are.");
            return Skipped();
        }

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await dbContext.CatalogItems.ToListAsync(cancellationToken);
        var matcher = FeedItemMatcher.Create(
            feed, rows.Select(row => new CatalogItemRef(row.PageId, row.GameItemId, row.Name, row.IsActive)));
        var active = rows.Where(row => row.IsActive).ToList();

        // The text printed on the tile, for questions that must not show the answer on the picture (T28).
        IReadOnlyDictionary<string, string>? shortNames = null;
        try
        {
            shortNames = await feedSource.GetShortNamesAsync(cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "The Tarkov.dev English texts are unavailable; the stored tile short names stay as they are.");
        }

        var shortNamesChanged = false;
        foreach (var row in shortNames is null ? [] : rows)
        {
            var feedId = matcher.FeedItemFor(row.PageId)?.Id;
            var shortName = feedId is not null && shortNames!.TryGetValue(feedId, out var text) ? text : null;
            if (row.FeedShortName != shortName)
            {
                row.FeedShortName = shortName;
                shortNamesChanged = true;
            }
        }

        if (shortNamesChanged)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        // 1. Items without a tile need the file names of their wiki page. Pages that changed since were already read
        //    by the import. The first time (an older database) the pages are read here, once.
        var needNames = active
            .Where(row => matcher.FeedItemFor(row.PageId) is null && row.ImageFilesRevisionId is null)
            .ToList();
        var (pagesRead, pageRequests) = await ReadWikiFileNamesAsync(needNames, cancellationToken);
        if (pagesRead > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        // 2. What does each item want?
        var plans = new List<Plan>();
        foreach (var row in active)
        {
            plans.Add(new Plan(row, WantedFor(row, matcher, feed)));
        }

        // 3. Resolve wiki file names to URLs, only for items whose wanted file differs from the stored one.
        var imageInfoRequests = await ResolveWikiFilesAsync(plans, cancellationToken);

        // 4. Decide: unchanged, clear, or download.
        var downloads = new List<Plan>();
        var clears = new List<CatalogItem>();
        var unchanged = 0;
        foreach (var plan in plans)
        {
            var row = plan.Row;
            var wanted = plan.Wanted;
            if (wanted is null)
            {
                // Undecided (names never read, or the wiki file does not exist): keep what is there.
                unchanged++;
                continue;
            }

            if (wanted.Kind == "none")
            {
                // Nothing wanted. Only the old wiki guess is dropped; a tile is never taken away.
                if (row.ImageStorageKey is not null && !HasTile(row))
                {
                    clears.Add(row);
                }
                else
                {
                    unchanged++;
                }

                continue;
            }

            if (HasTile(row) && !IsTile(wanted.Kind))
            {
                unchanged++;
                continue;
            }

            if (IsCurrent(row, wanted))
            {
                unchanged++;
                continue;
            }

            downloads.Add(plan);
        }

        // 5. Download what differs.
        Directory.CreateDirectory(imageStore.Directory);
        var failedPlans = await DownloadAndStoreAsync(dbContext, downloads, cancellationToken);
        var downloaded = downloads.Count - failedPlans.Count;
        var failed = failedPlans.Count;

        // 6. The feed can list a tile whose link is dead. An item that would have no picture, or only the old wiki guess,
        //    takes its wiki icon or 3D render. The tile stays wanted, so every sync tries it again.
        var withoutPicture = failedPlans
            .Where(plan => IsTile(plan.Wanted!.Kind) && !HasChosenPicture(plan.Row))
            .Select(plan => plan.Row)
            .ToList();
        if (withoutPicture.Count > 0)
        {
            var (fallbackPages, fallbackRequests) = await ReadWikiFileNamesAsync(
                withoutPicture.Where(row => row.ImageFilesRevisionId is null).ToList(), cancellationToken);
            pagesRead += fallbackPages;
            pageRequests += fallbackRequests;
            await dbContext.SaveChangesAsync(cancellationToken);

            var fallbacks = withoutPicture.Select(row => new Plan(row, WikiWantedFor(row))).ToList();
            imageInfoRequests += await ResolveWikiFilesAsync(fallbacks, cancellationToken);
            fallbacks.RemoveAll(plan => plan.Wanted?.Url is null);
            var failedFallbacks = await DownloadAndStoreAsync(dbContext, fallbacks, cancellationToken);
            downloaded += fallbacks.Count - failedFallbacks.Count;
            failed += failedFallbacks.Count;
            logger.LogWarning(
                "{Count} item(s) without a picture have a dead tile link; {Fallbacks} now use the wiki picture: {Items}.",
                withoutPicture.Count, fallbacks.Count - failedFallbacks.Count,
                string.Join(", ", withoutPicture.Select(row => row.Name)));
        }

        foreach (var row in clears)
        {
            row.ImageStorageKey = null;
            row.ImageSourceUrl = null;
            row.ImageSource = null;
            row.ImageSourceFile = null;
        }

        if (clears.Count > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            foreach (var row in clears)
            {
                DeleteLocalFiles(row.PageId, keep: null);
            }
        }

        var bySource = active
            .GroupBy(row => row.ImageStorageKey is null ? "none" : row.ImageSource ?? "legacy")
            .ToDictionary(group => group.Key, group => group.Count());
        var result = new ImageSyncResult(
            false, active.Count, unchanged, downloaded, failed, clears.Count, pagesRead, pageRequests,
            imageInfoRequests, bySource);
        logger.LogInformation(
            "Images: {Items} items, {Unchanged} unchanged, {Downloaded} downloaded, {Failed} failed, {Cleared} cleared; "
            + "{PageRequests} page and {ImageInfoRequests} imageinfo requests. By source: {Sources}.",
            result.Items, result.Unchanged, result.Downloaded, result.DownloadsFailed, result.Cleared,
            result.PageRequests, result.ImageInfoRequests,
            string.Join(", ", bySource.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key} {pair.Value}")));
        if (downloaded > 0 || clears.Count > 0)
        {
            questionGenerator.RefreshCatalog();
        }

        return result;
    }

    private static ImageSyncResult Skipped() =>
        new(true, 0, 0, 0, 0, 0, 0, 0, 0, new Dictionary<string, int>());

    private static bool IsTile(string kind) => kind is Tile or PresetTile;

    private static bool HasTile(CatalogItem row) => row.ImageSource is Tile or PresetTile && row.ImageStorageKey is not null;

    /// <summary>True when the item has a picture on disk that this sync chose, not the old wiki guess (no source).</summary>
    private bool HasChosenPicture(CatalogItem row) =>
        row.ImageStorageKey is not null
        && row.ImageSource is not null
        && File.Exists(Path.Combine(imageStore.Directory, Path.GetFileName(row.ImageStorageKey)));

    /// <summary>Reads the infobox file names of the pages into the rows. The caller saves.</summary>
    private async Task<(int PagesRead, int Requests)> ReadWikiFileNamesAsync(
        IReadOnlyCollection<CatalogItem> rows,
        CancellationToken cancellationToken)
    {
        var pagesRead = 0;
        var requests = 0;
        foreach (var batch in rows.Chunk(PageBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                requests++;
                var pages = await apiClient.GetPageContentsAsync(batch.Select(row => row.PageId).ToArray(), cancellationToken);
                var byId = batch.ToDictionary(row => row.PageId);
                foreach (var page in pages)
                {
                    if (!byId.TryGetValue(page.PageId, out var row))
                    {
                        continue;
                    }

                    var files = WikiCatalogParser.ParseInfobox(page.Wikitext) is { } infobox
                        ? WikiCatalogParser.ReadImageFiles(infobox)
                        : new InfoboxImageFiles(null, null);
                    row.WikiIconFile = files.Icon;
                    row.WikiImageFile = files.Image;
                    row.ImageFilesRevisionId = page.RevisionId;
                    pagesRead++;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not read {Count} wiki pages for their image names; they are retried next sync.", batch.Length);
            }
        }

        return (pagesRead, requests);
    }

    /// <summary>
    /// Downloads, saves and only then deletes stale files, in chunks so a stopped run keeps its progress. Returns the
    /// plans whose download failed; their rows and files are untouched.
    /// </summary>
    private async Task<List<Plan>> DownloadAndStoreAsync(
        CatalogDbContext dbContext,
        IReadOnlyCollection<Plan> plans,
        CancellationToken cancellationToken)
    {
        var failed = new List<Plan>();
        foreach (var chunk in plans.Chunk(SaveEvery))
        {
            var results = await DownloadChunkAsync(chunk, cancellationToken);
            var staleFor = new List<(long PageId, string? Keep)>();
            foreach (var (plan, storageKey) in results)
            {
                if (storageKey is null)
                {
                    failed.Add(plan);
                    continue;
                }

                var row = plan.Row;
                row.ImageStorageKey = storageKey;
                row.ImageSourceUrl = plan.Wanted!.Url;
                row.ImageSource = plan.Wanted.Kind;
                row.ImageSourceFile = plan.Wanted.File;
                staleFor.Add((row.PageId, Path.GetFileName(storageKey)));
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            foreach (var (pageId, keep) in staleFor)
            {
                DeleteLocalFiles(pageId, keep);
            }
        }

        return failed;
    }

    private bool IsCurrent(CatalogItem row, Wanted wanted)
    {
        if (row.ImageStorageKey is null
            || row.ImageSource != wanted.Kind
            || !File.Exists(Path.Combine(imageStore.Directory, Path.GetFileName(row.ImageStorageKey))))
        {
            return false;
        }

        // Wiki files: the same file name means the same image, no need to ask the wiki again.
        return wanted.Url is null
            ? string.Equals(row.ImageSourceFile, wanted.File, StringComparison.Ordinal)
            : string.Equals(row.ImageSourceUrl, wanted.Url, StringComparison.Ordinal);
    }

    /// <summary>
    /// The wanted source of an item. Null: cannot be decided now. A wiki source has a null <c>Url</c> until
    /// <see cref="ResolveWikiFilesAsync"/> has resolved it.
    /// </summary>
    private static Wanted? WantedFor(CatalogItem row, FeedItemMatcher matcher, TarkovFeedItems feed)
    {
        if (matcher.FeedItemFor(row.PageId) is { } feedItem)
        {
            // Decided by Gil (2026-12-14): the inventory tile (gridImageLink: coloured background and short name).
            // To switch to the plain drawing later, read feedItem.Json "image512pxLink" (https://assets.tarkov.dev/{id}-512.webp,
            // 20-110 KB) or "image8xLink" (-8x.webp, up to 640 KB) here instead, and for the preset below.
            if (feedItem.DefaultPresetId is not null
                && feed.Get(feedItem.DefaultPresetId) is { GridImageUrl: { Length: > 0 } presetTile })
            {
                return new Wanted(PresetTile, presetTile, null);
            }

            if (!string.IsNullOrWhiteSpace(feedItem.GridImageUrl))
            {
                return new Wanted(Tile, feedItem.GridImageUrl, null);
            }
        }

        return WikiWantedFor(row);
    }

    /// <summary>The wiki icon, else the 3D render, else nothing. Null: the page was never read for its file names.</summary>
    private static Wanted? WikiWantedFor(CatalogItem row)
    {
        if (row.ImageFilesRevisionId is null)
        {
            return null;
        }

        if (row.WikiIconFile is not null)
        {
            return new Wanted(Icon, null, row.WikiIconFile);
        }

        return row.WikiImageFile is not null
            ? new Wanted(Image, null, row.WikiImageFile)
            : new Wanted("none", null, null);
    }

    /// <summary>
    /// Fills in the URL of wiki sources. An icon the wiki does not have falls back to the 3D render. Returns the
    /// number of imageinfo requests. Items whose stored source file is the wanted one are not asked about.
    /// </summary>
    private async Task<int> ResolveWikiFilesAsync(List<Plan> plans, CancellationToken cancellationToken)
    {
        var requests = 0;
        for (var round = 0; round < 2; round++)
        {
            var open = plans
                .Where(plan => plan.Wanted is { Url: null, File: not null, Kind: Icon or Image }
                    && !IsCurrent(plan.Row, plan.Wanted))
                .ToList();
            if (open.Count == 0)
            {
                break;
            }

            var names = open.Select(plan => plan.Wanted!.File!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            IReadOnlyDictionary<string, WikiFileUrl> urls;
            try
            {
                requests += (names.Length + 49) / 50;
                urls = await apiClient.GetFileUrlsAsync(names, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not resolve {Count} wiki image files; the images stay as they are.", names.Length);
                foreach (var plan in open)
                {
                    plan.Wanted = null;
                }

                break;
            }

            foreach (var plan in open)
            {
                var wanted = plan.Wanted!;
                if (urls.TryGetValue(wanted.File!, out var url))
                {
                    plan.Wanted = wanted with { Url = url.Url };
                }
                else if (wanted.Kind == Icon && plan.Row.WikiImageFile is not null)
                {
                    plan.Wanted = new Wanted(Image, null, plan.Row.WikiImageFile);
                }
                else
                {
                    // The wiki answered and has no such file (and no 3D render to fall back to): no image.
                    plan.Wanted = new Wanted("none", null, null);
                }
            }
        }

        // Anything still unresolved after two rounds is left alone.
        foreach (var plan in plans.Where(plan => plan.Wanted is { Kind: Icon or Image, Url: null } && !IsCurrent(plan.Row, plan.Wanted)))
        {
            plan.Wanted = null;
        }

        return requests;
    }

    private async Task<List<(Plan Plan, string? StorageKey)>> DownloadChunkAsync(
        IReadOnlyCollection<Plan> chunk,
        CancellationToken cancellationToken)
    {
        using var limit = new SemaphoreSlim(DownloadConcurrency);
        var tasks = chunk.Select(async plan =>
        {
            await limit.WaitAsync(cancellationToken);
            try
            {
                return (plan, await DownloadAsync(plan, cancellationToken));
            }
            finally
            {
                limit.Release();
            }
        });
        return (await Task.WhenAll(tasks)).ToList();
    }

    /// <summary>Downloads one image to the disk. Returns its storage key, or null when it failed (old file untouched).</summary>
    private async Task<string?> DownloadAsync(Plan plan, CancellationToken cancellationToken)
    {
        var wanted = plan.Wanted!;
        var url = wanted.Url!;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            HttpClient client;
            if (IsTile(wanted.Kind))
            {
                client = httpClientFactory.CreateClient("tarkov-assets");
            }
            else
            {
                client = httpClientFactory.CreateClient("tarkov-wiki");
                request.Headers.Referrer = new Uri("https://escapefromtarkov.fandom.com/");
            }

            using var response = await client.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            if (bytes.Length == 0)
            {
                throw new InvalidDataException("The image is empty.");
            }

            var extension = ImageFileTypes.GetExtension(response.Content.Headers.ContentType?.MediaType, url);
            var fileName = $"{plan.Row.PageId}{extension}";
            var path = Path.Combine(imageStore.Directory, fileName);
            var temporary = path + ".tmp";
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
            File.Move(temporary, path, overwrite: true);
            return $"images/{fileName}";
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // One bad image (HTTP error, timeout, empty file, disk error) keeps the old file and URL; the next sync retries.
            logger.LogWarning(exception, "Could not download the {Kind} image for page {PageId}.", wanted.Kind, plan.Row.PageId);
            return null;
        }
    }

    /// <summary>Deletes the local files of a page except the one in use. Only called after the database was saved.</summary>
    private void DeleteLocalFiles(long pageId, string? keep)
    {
        foreach (var path in Directory.EnumerateFiles(imageStore.Directory, $"{pageId}.*"))
        {
            var name = Path.GetFileName(path);
            // "12.webp" and "12.webp.tmp" belong to page 12; "123.webp" does not match "12.*".
            if (string.Equals(name, keep, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                File.Delete(path);
            }
            catch (IOException exception)
            {
                logger.LogWarning(exception, "Could not delete the old image file {File}.", name);
            }
        }
    }

    private sealed record Wanted(string Kind, string? Url, string? File);

    private sealed class Plan(CatalogItem row, Wanted? wanted)
    {
        public CatalogItem Row { get; } = row;
        public Wanted? Wanted { get; set; } = wanted;
    }
}

public static class ImageFileTypes
{
    public static string GetExtension(string? mediaType, string imageUrl)
    {
        var extension = mediaType?.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            "image/svg+xml" => ".svg",
            _ => null
        };
        if (extension is not null)
        {
            return extension;
        }

        var path = new Uri(imageUrl).AbsolutePath;
        foreach (var candidate in new[] { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg" })
        {
            if (path.Contains(candidate, StringComparison.OrdinalIgnoreCase))
            {
                return candidate == ".jpeg" ? ".jpg" : candidate;
            }
        }

        throw new InvalidDataException($"The image has no known type: {imageUrl}");
    }
}
