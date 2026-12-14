using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TenThousandHours.Configuration;
using TenThousandHours.Data;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>Pages the importer skips are recorded and offered again only when the wiki page changes.</summary>
public sealed class WikiSkipTests : IAsyncLifetime
{
    private const string Item = "{{Infobox item\n|weight = 1 kg\n}}";
    private const string Plain = "Just text, no infobox.";

    private readonly TestCatalog _catalog = new();
    private readonly FakeWeb _web = new();
    private readonly WikiCatalogImporter _importer;
    private readonly WikiChangeMonitor _monitor;

    public WikiSkipTests()
    {
        var generator = TestCatalog.CreateGenerator(_catalog);
        var wiki = new WikiCatalogApiClient(_web, Options.Create(new WikiSyncOptions { ApiUrl = "https://wiki.test/api.php" }));
        var prices = new TarkovTraderPriceSyncClient(
            _web, new TarkovFeedSource(_web), _catalog, generator, NullLogger<TarkovTraderPriceSyncClient>.Instance);
        _importer = new WikiCatalogImporter(wiki, _catalog, generator, prices, NullLogger<WikiCatalogImporter>.Instance);
        _monitor = new WikiChangeMonitor(
            _catalog,
            new WikiRecentChangesClient(_web, Options.Create(new WikiSyncOptions { ApiUrl = "https://wiki.test/api.php" })),
            NullLogger<WikiChangeMonitor>.Instance);
    }

    public async ValueTask InitializeAsync() => await _catalog.SaveAsync(CancellationToken.None);

    public ValueTask DisposeAsync() => _catalog.DisposeAsync();

    private void List(string category, long pageId, string title, string text, long revision = 1)
    {
        if (!_web.Categories.TryGetValue(category, out var members))
        {
            _web.Categories[category] = members = [];
        }

        members.RemoveAll(member => member.PageId == pageId);
        members.Add((pageId, title));
        _web.AddPage(pageId, title, text, revision);
    }

    private async Task<Dictionary<long, WikiSkippedPage>> SkipsAsync()
    {
        await using var db = _catalog.CreateDbContext();
        return await db.WikiSkippedPages.AsNoTracking().ToDictionaryAsync(skip => skip.PageId);
    }

    private async Task<CatalogItem?> ItemAsync(long pageId)
    {
        await using var db = _catalog.CreateDbContext();
        return await db.CatalogItems.AsNoTracking().SingleOrDefaultAsync(item => item.PageId == pageId);
    }

    private async Task<WikiSourcePage?> SourceAsync(long pageId)
    {
        await using var db = _catalog.CreateDbContext();
        return await db.WikiSourcePages.AsNoTracking().SingleOrDefaultAsync(page => page.PageId == pageId);
    }

    private Task DiscoverAsync() => _importer.DiscoverAndImportNewPagesAsync(CancellationToken.None);

    private async Task SyncOnceAsync()
    {
        await _monitor.CheckForChangesAsync(CancellationToken.None);
        await _importer.ProcessPendingPagesAsync(CancellationToken.None);
        await DiscoverAsync();
    }

    [Fact]
    public async Task A_skipped_page_is_recorded_with_its_reason_and_not_offered_again()
    {
        List("Items", 100, "Bolt", Item);
        List("Items", 101, "Notes page", Plain);
        List("Items", 102, "Quest thing", "{{Infobox quest\n|x = 1\n}}");
        List("Quests", 103, "Quest list", Plain);
        _web.AddPage(103, "Quest list", Plain);

        await DiscoverAsync();

        var skips = await SkipsAsync();
        Assert.Equal([101L, 102L, 103L], skips.Keys.Order());
        Assert.Equal(SkipReasons.NoInfobox, skips[101].Reason);
        Assert.Equal(SkipReasons.QuestInfobox, skips[102].Reason);
        Assert.Equal(SkipReasons.NotQuestPage, skips[103].Reason);
        Assert.Equal("Notes page", skips[101].Title);
        Assert.Equal(1, skips[101].RevisionId);
        Assert.Equal(PageSkipRules.Version, skips[101].RuleVersion);
        Assert.NotNull(await ItemAsync(100));
        Assert.Null(await ItemAsync(101));
        var requestsAfterFirst = _web.PageContentRequests;

        await SyncOnceAsync();

        Assert.Equal(requestsAfterFirst, _web.PageContentRequests);
        Assert.Equal(3, (await SkipsAsync()).Count);
    }

    [Fact]
    public async Task A_page_that_changes_is_offered_again_and_a_usable_page_loses_its_record()
    {
        List("Items", 101, "Notes page", Plain, revision: 5);
        await DiscoverAsync();
        Assert.Contains(101, (await SkipsAsync()).Keys);

        // An older or equal revision in the change list is not a change.
        _web.RecentChanges.Add((101, 5, "Notes page"));
        await SyncOnceAsync();
        Assert.Contains(101, (await SkipsAsync()).Keys);
        Assert.Equal(1, _web.PageContentRequests);

        // The page was edited and has an infobox now.
        List("Items", 101, "Notes page", Item, revision: 6);
        _web.RecentChanges.Add((101, 6, "Notes page"));
        await SyncOnceAsync();

        Assert.Empty(await SkipsAsync());
        var item = await ItemAsync(101);
        Assert.True(item!.IsActive);
        Assert.Equal(6, (await SourceAsync(101))!.ImportedRevisionId);
    }

    [Fact]
    public async Task A_changed_page_that_is_still_unusable_is_recorded_at_the_new_revision()
    {
        List("Items", 101, "Notes page", Plain, revision: 5);
        await DiscoverAsync();

        List("Items", 101, "Notes page", "Still " + Plain, revision: 6);
        _web.RecentChanges.Add((101, 6, "Notes page"));
        await SyncOnceAsync();
        var requests = _web.PageContentRequests;
        Assert.Equal(6, (await SkipsAsync())[101].RevisionId);

        await SyncOnceAsync();
        Assert.Equal(requests, _web.PageContentRequests);
    }

    [Fact]
    public async Task A_failed_request_records_nothing_and_the_pages_are_retried()
    {
        List("Items", 101, "Notes page", Plain);
        _web.PageContentsFail = true;

        await Assert.ThrowsAsync<HttpRequestException>(DiscoverAsync);
        Assert.Empty(await SkipsAsync());

        _web.PageContentsFail = false;
        await DiscoverAsync();
        Assert.Contains(101, (await SkipsAsync()).Keys);
    }

    [Fact]
    public async Task A_page_the_wiki_returns_no_content_for_is_not_recorded()
    {
        _web.Categories["Items"] = [(104, "Deleted page")];

        await DiscoverAsync();

        Assert.Empty(await SkipsAsync());
    }

    [Fact]
    public async Task A_renamed_page_is_looked_at_again()
    {
        List("Items", 101, "Notes page", Plain);
        await DiscoverAsync();
        var requests = _web.PageContentRequests;

        List("Items", 101, "Bolt (new name)", Item, revision: 2);
        await DiscoverAsync();

        Assert.True(_web.PageContentRequests > requests);
        Assert.Empty(await SkipsAsync());
        Assert.Equal("Bolt (new name)", (await ItemAsync(101))!.Name);
    }

    [Fact]
    public async Task A_page_the_wiki_no_longer_lists_is_forgotten()
    {
        List("Items", 101, "Notes page", Plain);
        List("Items", 102, "Other notes", Plain);
        await DiscoverAsync();

        _web.Categories["Items"].RemoveAll(member => member.PageId == 101);
        await DiscoverAsync();

        Assert.Equal([102L], (await SkipsAsync()).Keys);
    }

    [Fact]
    public async Task Changing_the_rules_offers_the_old_records_again_once()
    {
        List("Items", 101, "Notes page", Plain);
        await DiscoverAsync();
        await using (var db = _catalog.CreateDbContext())
        {
            await db.WikiSkippedPages.ExecuteUpdateAsync(set => set.SetProperty(skip => skip.RuleVersion, PageSkipRules.Version - 1), TestContext.Current.CancellationToken);
        }

        var requests = _web.PageContentRequests;
        await DiscoverAsync();
        Assert.Equal(requests + 1, _web.PageContentRequests);
        Assert.Equal(PageSkipRules.Version, (await SkipsAsync())[101].RuleVersion);

        await DiscoverAsync();
        Assert.Equal(requests + 1, _web.PageContentRequests);
    }

    [Fact]
    public async Task A_catalog_page_that_becomes_unusable_is_deactivated_and_stays_inactive()
    {
        List("Items", 100, "Bolt", Item, revision: 1);
        await DiscoverAsync();
        Assert.True((await ItemAsync(100))!.IsActive);

        List("Items", 100, "Bolt", Plain, revision: 2);
        _web.RecentChanges.Add((100, 2, "Bolt"));
        await SyncOnceAsync();

        Assert.False((await ItemAsync(100))!.IsActive);
        Assert.Null((await SourceAsync(100))!.PendingRevisionId);
        Assert.Equal(SkipReasons.NoInfobox, (await SkipsAsync())[100].Reason);
        var requests = _web.PageContentRequests;

        // The wiki still lists it, and nothing reactivates it or asks for it again.
        await SyncOnceAsync();
        Assert.False((await ItemAsync(100))!.IsActive);
        Assert.Equal(requests, _web.PageContentRequests);

        // It is fixed: the next edit imports it and removes the record.
        List("Items", 100, "Bolt", Item, revision: 3);
        _web.RecentChanges.Add((100, 3, "Bolt"));
        await SyncOnceAsync();
        Assert.True((await ItemAsync(100))!.IsActive);
        Assert.Empty(await SkipsAsync());
    }
}
