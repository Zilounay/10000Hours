using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TenThousandHours.Data;
using TenThousandHours.Questions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace TenThousandHours.Services;

public sealed class WikiCatalogImporter(
    WikiCatalogApiClient apiClient,
    IDbContextFactory<CatalogDbContext> dbContextFactory,
    QuizQuestionGenerator questionGenerator,
    TarkovTraderPriceSyncClient traderPriceSyncClient,
    ILogger<WikiCatalogImporter> logger)
{
    private const int PageBatchSize = 50;

    private static readonly CategoryRoot[] CategoryRoots =
    [
        new("Items", "item", 0),
        new("Weapons", "weapon", 10),
        new("Ammunition", "ammunition", 10),
        new("Weapon parts & mods", "weapon_mod", 10),
        new("Medical supplies", "medical", 10),
        new("Medical treatment", "medical", 10),
        new("Food", "food", 10),
        // The drinks are a category of their own, next to Food (T26: "this drink", hydration questions).
        new("Drinks", "food", 10),
        new("Armor vests", "armor", 10),
        new("Armor plates", "armor", 10),
        new("Headwear", "gear", 10),
        new("Backpacks", "gear", 10),
        new("Gear", "gear", 10),
        new("Gear mods", "gear", 10),
        new("Quests", "quest", 100)
    ];

    public async Task ImportInitialCatalogAsync(CancellationToken cancellationToken)
    {
        var discoveredPages = await DiscoverPagesAsync(cancellationToken);
        logger.LogInformation(
            "Discovered {ItemCount} item candidates and {QuestCount} quest candidates on the Tarkov Wiki.",
            discoveredPages.Values.Count(page => page.EntityKind != "quest"),
            discoveredPages.Values.Count(page => page.EntityKind == "quest"));

        await ImportPagesAsync(discoveredPages, cancellationToken);
        await PruneSkipRecordsAsync(discoveredPages.Keys, cancellationToken);
        await SyncActiveFlagsAsync(discoveredPages.Keys, cancellationToken);
        await ProcessPendingPagesAsync(cancellationToken);
        await traderPriceSyncClient.SyncPricesAsync(cancellationToken);
    }

    public async Task DiscoverAndImportNewPagesAsync(CancellationToken cancellationToken)
    {
        var discoveredPages = await DiscoverPagesAsync(cancellationToken);
        await PruneSkipRecordsAsync(discoveredPages.Keys, cancellationToken);
        await RejudgeStoredPagesAsync(cancellationToken);

        Dictionary<long, PageTarget> offered;
        await using (var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken))
        {
            var trackedIds = await dbContext.WikiSourcePages
                .Select(page => page.PageId)
                .ToHashSetAsync(cancellationToken);
            var skipped = await dbContext.WikiSkippedPages
                .AsNoTracking()
                .ToDictionaryAsync(skip => skip.PageId, cancellationToken);

            // A skipped page is offered again only when the rules changed or its title changed (a rename shows up in
            // the category listing; an edit is seen by the change monitor, which removes the record). Tracked pages
            // are refreshed through their pending revision, not here.
            offered = discoveredPages
                .Where(page => skipped.TryGetValue(page.Key, out var skip)
                    ? skip.RuleVersion != PageSkipRules.Version
                        || !string.Equals(skip.Title, page.Value.Title, StringComparison.Ordinal)
                    : !trackedIds.Contains(page.Key))
                .ToDictionary(page => page.Key, page => page.Value);
            logger.LogInformation(
                "Discovered {DiscoveredCount} pages: {OfferedCount} offered to the importer, {SkippedCount} skipped before and unchanged, {TrackedCount} already tracked.",
                discoveredPages.Count,
                offered.Count,
                discoveredPages.Keys.Count(skipped.ContainsKey) - offered.Keys.Count(skipped.ContainsKey),
                trackedIds.Count);
        }

        if (offered.Count > 0)
        {
            logger.LogInformation("Importing {PageCount} newly discovered or re-checked Tarkov Wiki pages.", offered.Count);
            await ImportPagesAsync(offered, cancellationToken);
        }

        // After the import, so that the skip records are current: skipped items are not reactivated.
        await SyncActiveFlagsAsync(discoveredPages.Keys, cancellationToken);
    }

    // Applies the title and infobox-template rules (keys, maps) to what is already stored, so that a rule change reaches
    // the catalog without downloading its pages again. A stored item the rules now exclude gets a skip record (it is
    // deactivated and stays so); a record of such a rule that no longer applies is removed, and the item comes back at
    // the end of the sync. Records are renewed to the current rule version so that the importer does not fetch them.
    // The wiki's list of pages using an excluded infobox comes in one request; if it fails nothing is changed.
    private async Task RejudgeStoredPagesAsync(CancellationToken cancellationToken)
    {
        var templatePages = new HashSet<long>();
        foreach (var template in PageSkipRules.ExcludedTemplates)
        {
            var users = await apiClient.GetPageIdsUsingTemplateAsync(template, cancellationToken);
            if (users.Count == 0)
            {
                // An excluded template always has pages. An empty list would bring every excluded item back.
                logger.LogWarning("The wiki lists no page that uses {Template}; the stored catalog is not judged again.", template);
                return;
            }

            templatePages.UnionWith(users);
        }

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var pages = await dbContext.WikiSourcePages
            .Where(page => page.EntityKind != "quest")
            .ToDictionaryAsync(page => page.PageId, cancellationToken);
        var skips = await dbContext.WikiSkippedPages.ToDictionaryAsync(skip => skip.PageId, cancellationToken);
        var items = await dbContext.CatalogItems
            .Select(item => new { item.PageId, item.Name })
            .ToDictionaryAsync(item => item.PageId, item => item.Name, cancellationToken);

        int added = 0, renewed = 0, removed = 0;
        foreach (var (pageId, page) in pages)
        {
            if (!items.ContainsKey(pageId))
            {
                continue;
            }

            var reason = PageSkipRules.EvaluateStoredItem(page.Title, templatePages.Contains(pageId));
            if (!skips.TryGetValue(pageId, out var skip))
            {
                if (reason is null)
                {
                    continue;
                }

                dbContext.WikiSkippedPages.Add(new WikiSkippedPage
                {
                    PageId = pageId,
                    Title = page.Title,
                    RevisionId = page.ImportedRevisionId,
                    Reason = reason,
                    RuleVersion = PageSkipRules.Version,
                    SkippedAtUtc = DateTimeOffset.UtcNow
                });
                page.PendingRevisionId = null;
                page.PendingRevisionAtUtc = null;
                added++;
                logger.LogInformation("Excluded catalog item {PageId} \"{Title}\": {Reason}.", pageId, page.Title, reason);
            }
            else if (SkipReasons.IsLocal(skip.Reason))
            {
                if (reason is null)
                {
                    dbContext.WikiSkippedPages.Remove(skip);
                    removed++;
                    logger.LogInformation("Catalog item {PageId} \"{Title}\" is no longer excluded.", pageId, page.Title);
                }
                else if (skip.RuleVersion != PageSkipRules.Version || skip.Reason != reason || skip.Title != page.Title)
                {
                    skip.Reason = reason;
                    skip.Title = page.Title;
                    skip.RuleVersion = PageSkipRules.Version;
                    renewed++;
                }
            }
        }

        // A record of a local rule whose page is not in the catalog: judge it by its stored title.
        foreach (var skip in skips.Values.Where(skip => SkipReasons.IsLocal(skip.Reason) && !items.ContainsKey(skip.PageId)))
        {
            var reason = PageSkipRules.EvaluateStoredItem(skip.Title, templatePages.Contains(skip.PageId));
            if (reason is null)
            {
                dbContext.WikiSkippedPages.Remove(skip);
                removed++;
            }
            else if (skip.RuleVersion != PageSkipRules.Version || skip.Reason != reason)
            {
                skip.Reason = reason;
                skip.RuleVersion = PageSkipRules.Version;
                renewed++;
            }
        }

        if (dbContext.ChangeTracker.HasChanges())
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            logger.LogInformation(
                "Judged the stored catalog by the current rules: {Added} items newly excluded, {Renewed} records renewed, {Removed} records removed.",
                added,
                renewed,
                removed);
        }
    }

    // A page the wiki no longer lists (deleted, or moved out of every item category) is forgotten, so that it is
    // looked at again if it comes back.
    private async Task PruneSkipRecordsAsync(
        IReadOnlyCollection<long> discoveredPageIds,
        CancellationToken cancellationToken)
    {
        if (discoveredPageIds.Count == 0)
        {
            return;
        }

        var discovered = discoveredPageIds.ToHashSet();
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var gone = (await dbContext.WikiSkippedPages
                .Select(skip => skip.PageId)
                .ToListAsync(cancellationToken))
            .Where(pageId => !discovered.Contains(pageId))
            .ToArray();
        foreach (var chunk in gone.Chunk(500))
        {
            await dbContext.WikiSkippedPages
                .Where(skip => chunk.Contains(skip.PageId))
                .ExecuteDeleteAsync(cancellationToken);
        }

        if (gone.Length > 0)
        {
            logger.LogInformation("Forgot {PageCount} skip records of pages the wiki no longer lists.", gone.Length);
        }
    }

    public async Task ProcessPendingPagesAsync(CancellationToken cancellationToken)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var pendingPages = await dbContext.WikiSourcePages
            .Where(page => page.PendingRevisionId != null)
            .ToListAsync(cancellationToken);
        if (pendingPages.Count == 0)
        {
            return;
        }

        var pendingPageIds = pendingPages.Select(page => page.PageId).ToArray();
        var itemCategories = await dbContext.CatalogItems
            .Where(item => pendingPageIds.Contains(item.PageId))
            .ToDictionaryAsync(item => item.PageId, item => item.CategoryKey, cancellationToken);
        var targets = pendingPages.ToDictionary(
            page => page.PageId,
            page => new PageTarget(
                page.EntityKind,
                itemCategories.TryGetValue(page.PageId, out var category) ? category : "item",
                Title: page.Title));

        logger.LogInformation("Refreshing {PageCount} changed Tarkov Wiki pages.", targets.Count);
        await ImportPagesAsync(targets, cancellationToken);
    }

    private async Task<Dictionary<long, PageTarget>> DiscoverPagesAsync(CancellationToken cancellationToken)
    {
        var discovered = new Dictionary<long, PageTarget>();
        var processedCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var categories = new Queue<CategoryRoot>();

        foreach (var root in CategoryRoots)
        {
            categories.Enqueue(root);
        }

        while (categories.TryDequeue(out var category))
        {
            if (!processedCategories.Add(category.Title))
            {
                continue;
            }

            var members = await apiClient.GetCategoryMembersAsync(category.Title, cancellationToken);
            foreach (var member in members)
            {
                if (member.NamespaceId == 14)
                {
                    categories.Enqueue(new CategoryRoot(
                        member.Title["Category:".Length..],
                        category.EntityKind,
                        category.Priority));
                    continue;
                }

                if (!discovered.TryGetValue(member.PageId, out var current)
                    || category.Priority > current.Priority)
                {
                    discovered[member.PageId] = new PageTarget(
                        category.EntityKind,
                        category.EntityKind == "quest" ? "quest" : category.EntityKind,
                        category.Priority,
                        member.Title);
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        }

        return discovered;
    }

    private async Task ImportPagesAsync(
        IReadOnlyDictionary<long, PageTarget> targets,
        CancellationToken cancellationToken)
    {
        var pageIds = targets.Keys.ToArray();
        var importedCount = 0;
        var skippedByReason = new Dictionary<string, int>();

        for (var offset = 0; offset < pageIds.Length; offset += PageBatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batchIds = pageIds.Skip(offset).Take(PageBatchSize).ToArray();
            var pageContents = await apiClient.GetPageContentsAsync(batchIds, cancellationToken);
            var itemPageIdsToReplace = new List<long>();

            await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var trackedPages = await dbContext.WikiSourcePages
                .Where(page => batchIds.Contains(page.PageId))
                .ToDictionaryAsync(page => page.PageId, cancellationToken);
            var itemRows = await dbContext.CatalogItems
                .Where(item => batchIds.Contains(item.PageId))
                .ToDictionaryAsync(item => item.PageId, cancellationToken);
            var questRows = await dbContext.QuestRecords
                .Where(quest => batchIds.Contains(quest.PageId))
                .ToDictionaryAsync(quest => quest.PageId, cancellationToken);
            var skipRows = await dbContext.WikiSkippedPages
                .Where(skip => batchIds.Contains(skip.PageId))
                .ToDictionaryAsync(skip => skip.PageId, cancellationToken);
            var statCategories = await dbContext.StatCategories
                .ToDictionaryAsync(category => category.Key, cancellationToken);

            // The wiki answers without content for a page that is gone. Nothing is recorded: without a revision there
            // is nothing to compare, and a page that is gone is not discovered next time.
            var answeredIds = pageContents.Select(content => content.PageId).ToHashSet();
            foreach (var missingId in batchIds.Where(id => !answeredIds.Contains(id)))
            {
                logger.LogInformation("The wiki returned no content for page {PageId}; it is not recorded.", missingId);
            }

            foreach (var page in pageContents)
            {
                if (!targets.TryGetValue(page.PageId, out var target))
                {
                    continue;
                }

                var infobox = WikiCatalogParser.ParseInfobox(page.Wikitext);
                var isQuest = target.EntityKind == "quest";
                var skipReason = PageSkipRules.Evaluate(page.Title, target.EntityKind, page.Wikitext, infobox);
                if (skipReason is not null)
                {
                    RecordSkip(dbContext, page, skipReason, trackedPages, itemRows, skipRows);
                    skippedByReason[skipReason] = skippedByReason.GetValueOrDefault(skipReason) + 1;
                    logger.LogInformation(
                        "Skipped page {PageId} \"{Title}\" at revision {RevisionId}: {Reason}.",
                        page.PageId,
                        page.Title,
                        page.RevisionId,
                        skipReason);
                    continue;
                }

                // A page that is usable now (new infobox, renamed, rules changed) is no longer skipped.
                if (skipRows.Remove(page.PageId, out var oldSkip))
                {
                    dbContext.WikiSkippedPages.Remove(oldSkip);
                }

                if (!trackedPages.TryGetValue(page.PageId, out var sourcePage))
                {
                    sourcePage = new WikiSourcePage { PageId = page.PageId };
                    trackedPages.Add(page.PageId, sourcePage);
                    dbContext.WikiSourcePages.Add(sourcePage);
                }

                sourcePage.NamespaceId = page.NamespaceId;
                sourcePage.Title = page.Title;
                sourcePage.CanonicalUrl = BuildCanonicalUrl(page.Title);
                sourcePage.EntityKind = target.EntityKind;
                sourcePage.ImportedRevisionId = page.RevisionId;
                sourcePage.ImportedRevisionAtUtc = page.RevisionAtUtc;
                sourcePage.PendingRevisionId = null;
                sourcePage.PendingRevisionAtUtc = null;
                sourcePage.ImportedDataHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(page.Wikitext)));
                sourcePage.LastImportedAtUtc = DateTimeOffset.UtcNow;

                if (isQuest)
                {
                    UpsertQuest(dbContext, page, sourcePage, infobox, questRows);
                }
                else
                {
                    var item = UpsertItem(dbContext, page, sourcePage, target, infobox!, itemRows);
                    itemPageIdsToReplace.Add(page.PageId);

                    foreach (var parsedStat in infobox!.Stats.GroupBy(stat => stat.Key).Select(group => group.First()))
                    {
                        if (!statCategories.TryGetValue(parsedStat.Key, out var statCategory))
                        {
                            statCategory = new StatCategory
                            {
                                Key = parsedStat.Key,
                                DisplayName = parsedStat.DisplayName,
                                ValueKind = parsedStat.NumericValue is null ? "text" : "number",
                                CanonicalUnit = parsedStat.Unit,
                                ComparisonMode = parsedStat.NumericValue is null ? "none" : "numeric",
                                AliasesJson = "[]"
                            };
                            statCategories.Add(statCategory.Key, statCategory);
                            dbContext.StatCategories.Add(statCategory);
                        }
                        else if (parsedStat.NumericValue is not null
                            && statCategory.ComparisonMode != "numeric")
                        {
                            statCategory.DisplayName = parsedStat.DisplayName;
                            statCategory.ValueKind = "number";
                            statCategory.CanonicalUnit = parsedStat.Unit;
                            statCategory.ComparisonMode = "numeric";
                        }

                        dbContext.ItemStats.Add(new ItemStat
                        {
                            ItemPageId = page.PageId,
                            Item = item,
                            StatCategoryKey = statCategory.Key,
                            StatCategory = statCategory,
                            NumericValue = parsedStat.NumericValue,
                            TextValue = parsedStat.TextValue,
                            Unit = parsedStat.Unit ?? statCategory.CanonicalUnit,
                            ContextKey = string.Empty,
                            ContextJson = "{}",
                            OriginalValue = parsedStat.OriginalValue
                        });
                    }
                }

                importedCount++;
            }

            // Delete and re-insert wiki stats in one transaction. Only rows with an empty ContextKey are
            // wiki rows; the "trader:" price rows (non-empty ContextKey) must survive a re-import.
            await using (var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken))
            {
                if (itemPageIdsToReplace.Count > 0)
                {
                    await dbContext.ItemStats
                        .Where(stat => itemPageIdsToReplace.Contains(stat.ItemPageId)
                            && stat.ContextKey == string.Empty)
                        .ExecuteDeleteAsync(cancellationToken);
                }

                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            logger.LogInformation(
                "Imported {ImportedCount} of {CandidateCount} Tarkov Wiki pages.",
                Math.Min(offset + batchIds.Length, importedCount),
                pageIds.Length);
            await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
        }

        questionGenerator.RefreshCatalog();
        logger.LogInformation(
            "Tarkov Wiki import finished; {PageCount} pages were imported, {SkippedCount} skipped{Reasons}.",
            importedCount,
            skippedByReason.Values.Sum(),
            skippedByReason.Count == 0
                ? string.Empty
                : " (" + string.Join(", ", skippedByReason.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key} {pair.Value}")) + ")");
    }

    private static void RecordSkip(
        CatalogDbContext dbContext,
        WikiPageContent page,
        string reason,
        IReadOnlyDictionary<long, WikiSourcePage> trackedPages,
        IReadOnlyDictionary<long, CatalogItem> itemRows,
        IDictionary<long, WikiSkippedPage> skipRows)
    {
        if (!skipRows.TryGetValue(page.PageId, out var skip))
        {
            skip = new WikiSkippedPage { PageId = page.PageId };
            skipRows.Add(page.PageId, skip);
            dbContext.WikiSkippedPages.Add(skip);
        }

        skip.Title = page.Title;
        skip.RevisionId = page.RevisionId;
        skip.Reason = reason;
        skip.RuleVersion = PageSkipRules.Version;
        skip.SkippedAtUtc = DateTimeOffset.UtcNow;

        // A page that is already in the catalog stays there but is no longer used; its pending revision is answered.
        if (trackedPages.TryGetValue(page.PageId, out var sourcePage))
        {
            sourcePage.PendingRevisionId = null;
            sourcePage.PendingRevisionAtUtc = null;
        }

        if (itemRows.TryGetValue(page.PageId, out var item))
        {
            item.IsActive = false;
        }
    }

    private static CatalogItem UpsertItem(
        CatalogDbContext dbContext,
        WikiPageContent page,
        WikiSourcePage sourcePage,
        PageTarget target,
        ParsedInfobox infobox,
        IDictionary<long, CatalogItem> existingItems)
    {
        if (!existingItems.TryGetValue(page.PageId, out var item))
        {
            item = new CatalogItem { PageId = page.PageId, SourcePage = sourcePage };
            existingItems.Add(page.PageId, item);
            dbContext.CatalogItems.Add(item);
        }

        item.SourcePage = sourcePage;
        item.Name = page.Title;
        item.ShortName = FindShortName(infobox.Fields);
        item.IsActive = true;
        item.CategoryKey = target.CategoryKey;
        item.GameItemId = infobox.Fields.TryGetValue("node", out var gameItemId)
            ? WikiCatalogParser.CleanMarkup(gameItemId)
            : null;

        // Images are chosen later by ItemImageSync. Here only the file names of the infobox are kept.
        var imageFiles = WikiCatalogParser.ReadImageFiles(infobox);
        if (item.ImageFilesRevisionId != page.RevisionId)
        {
            item.ImageSourceFile = null;
        }

        item.WikiIconFile = imageFiles.Icon;
        item.WikiImageFile = imageFiles.Image;
        item.ImageFilesRevisionId = page.RevisionId;
        item.RequirementsJson = BuildRequirements(infobox.Fields);
        return item;
    }

    private static string? FindShortName(IReadOnlyDictionary<string, string> fields)
    {
        foreach (var key in new[] { "short name", "shortname", "short_name", "short" })
        {
            if (fields.TryGetValue(key, out var raw))
            {
                var cleaned = WikiCatalogParser.CleanMarkup(raw);
                if (cleaned.Length > 0)
                {
                    return cleaned;
                }
            }
        }

        return null;
    }

    // Items that no wiki category lists any more, or that the importer skipped, are marked inactive so the generator
    // skips them. Items that reappear are reactivated. A discovery that found nothing is treated as a failure.
    private async Task SyncActiveFlagsAsync(
        IReadOnlyCollection<long> discoveredPageIds,
        CancellationToken cancellationToken)
    {
        if (discoveredPageIds.Count == 0)
        {
            logger.LogWarning("Wiki discovery found no pages; leaving item IsActive flags unchanged.");
            return;
        }

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        // A page that was skipped on purpose counts as not listed: it is deactivated and never reactivated.
        var skippedIds = await dbContext.WikiSkippedPages
            .Select(skip => skip.PageId)
            .ToListAsync(cancellationToken);
        var discovered = discoveredPageIds.Except(skippedIds).ToHashSet();
        var flags = await dbContext.CatalogItems
            .AsNoTracking()
            .Select(item => new { item.PageId, item.IsActive })
            .ToListAsync(cancellationToken);
        var toDeactivate = flags.Where(f => f.IsActive && !discovered.Contains(f.PageId)).Select(f => f.PageId).ToArray();
        var toActivate = flags.Where(f => !f.IsActive && discovered.Contains(f.PageId)).Select(f => f.PageId).ToArray();

        foreach (var chunk in toDeactivate.Chunk(500))
        {
            await dbContext.CatalogItems
                .Where(item => chunk.Contains(item.PageId))
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.IsActive, false), cancellationToken);
        }

        foreach (var chunk in toActivate.Chunk(500))
        {
            await dbContext.CatalogItems
                .Where(item => chunk.Contains(item.PageId))
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.IsActive, true), cancellationToken);
        }

        if (toDeactivate.Length > 0 || toActivate.Length > 0)
        {
            logger.LogInformation(
                "Marked {Inactive} items inactive and {Active} items active again.",
                toDeactivate.Length,
                toActivate.Length);
            questionGenerator.RefreshCatalog();
        }
    }

    private static void UpsertQuest(
        CatalogDbContext dbContext,
        WikiPageContent page,
        WikiSourcePage sourcePage,
        ParsedInfobox? infobox,
        IDictionary<long, QuestRecord> existingQuests)
    {
        if (!existingQuests.TryGetValue(page.PageId, out var quest))
        {
            quest = new QuestRecord { PageId = page.PageId, SourcePage = sourcePage };
            existingQuests.Add(page.PageId, quest);
            dbContext.QuestRecords.Add(quest);
        }

        quest.SourcePage = sourcePage;
        quest.Name = page.Title;
        quest.Description = GetDescription(page.Wikitext);
        quest.RequirementsJson = BuildRequirements(infobox?.Fields);
        quest.ObjectivesJson = SerializeSection(page.Wikitext, "Objectives");
        quest.RewardsJson = SerializeSection(page.Wikitext, "Rewards");
    }

    private static string BuildRequirements(IReadOnlyDictionary<string, string>? fields)
    {
        if (fields is null)
        {
            return "[]";
        }

        var requirements = fields
            .Where(field =>
                field.Key.Contains("require", StringComparison.OrdinalIgnoreCase)
                || field.Key.Equals("trader", StringComparison.OrdinalIgnoreCase)
                || field.Key.Equals("given by", StringComparison.OrdinalIgnoreCase)
                || field.Key.Equals("previous", StringComparison.OrdinalIgnoreCase))
            .Select(field => new
            {
                kind = WikiCatalogParser.NormalizeStatKey(field.Key),
                sourceText = WikiCatalogParser.CleanMarkup(field.Value)
            })
            .Where(requirement => !string.IsNullOrWhiteSpace(requirement.sourceText));

        return JsonSerializer.Serialize(requirements);
    }

    private static string SerializeSection(string wikitext, string sectionName)
    {
        var lines = WikiCatalogParser.GetSectionLines(wikitext, sectionName)
            .Where(line => line.StartsWith('*') || line.StartsWith('#'))
            .Select(line => new
            {
                kind = "text",
                sourceText = WikiCatalogParser.CleanMarkup(line.TrimStart('*', '#', ' '))
            })
            .Where(objective => !string.IsNullOrWhiteSpace(objective.sourceText));
        return JsonSerializer.Serialize(lines);
    }

    private static string? GetDescription(string wikitext)
    {
        var lines = WikiCatalogParser.GetSectionLines(wikitext, "Description");
        var paragraph = lines.FirstOrDefault(line => !line.StartsWith('*') && !line.StartsWith('#'));
        if (paragraph is null)
        {
            return null;
        }

        var cleaned = WikiCatalogParser.CleanMarkup(paragraph);
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static string BuildCanonicalUrl(string title) =>
        $"https://escapefromtarkov.fandom.com/wiki/{Uri.EscapeDataString(title.Replace(' ', '_'))}";

    private sealed record CategoryRoot(string Title, string EntityKind, int Priority);

    private sealed record PageTarget(string EntityKind, string CategoryKey, int Priority = 0, string Title = "");
}
