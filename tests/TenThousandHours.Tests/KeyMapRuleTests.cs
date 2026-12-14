using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TenThousandHours.Configuration;
using TenThousandHours.Data;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>T18: keys and maps are left out of the catalog, also when they are already in it.</summary>
public sealed class KeyMapRuleTests : IAsyncLifetime
{
    private const string Item = "{{Infobox item\n|weight = 1 kg\n}}";
    private const string KeyBox = "{{Infobox key\n|usage = 5\n}}";

    private readonly TestCatalog _catalog = new();
    private readonly FakeWeb _web = new();
    private readonly WikiCatalogImporter _importer;

    public KeyMapRuleTests()
    {
        var generator = TestCatalog.CreateGenerator(_catalog);
        var wiki = new WikiCatalogApiClient(_web, Options.Create(new WikiSyncOptions { ApiUrl = "https://wiki.test/api.php" }));
        var prices = new TarkovTraderPriceSyncClient(
            _web, new TarkovFeedSource(_web), _catalog, generator, NullLogger<TarkovTraderPriceSyncClient>.Instance);
        _importer = new WikiCatalogImporter(wiki, _catalog, generator, prices, NullLogger<WikiCatalogImporter>.Instance);
    }

    public async ValueTask InitializeAsync() => await _catalog.SaveAsync(CancellationToken.None);

    public ValueTask DisposeAsync() => _catalog.DisposeAsync();

    [Theory]
    [InlineData("Factory emergency exit key", SkipReasons.Key)]
    [InlineData("Car keys", SkipReasons.Key)]
    [InlineData("Black Division encryption keys", SkipReasons.Key)]
    [InlineData("TerraGroup Labs master keycard", SkipReasons.Key)]
    [InlineData("Missam forklift key", SkipReasons.Key)]
    [InlineData("Case key", SkipReasons.Key)]
    [InlineData("Key to the closed premises of the Health Resort", SkipReasons.Key)]
    [InlineData("Jacket (114 key)", SkipReasons.Key)]
    [InlineData("Activated KRUGLOV'S RFID KEYCARD", SkipReasons.Key)]
    [InlineData("Factory plan map", SkipReasons.Map)]
    [InlineData("Topographic survey maps", SkipReasons.Map)]
    [InlineData("Map piece", SkipReasons.Map)]
    [InlineData("Minefield map (Woods)", SkipReasons.Map)]
    [InlineData("Key tool", null)]
    [InlineData("Key case", null)]
    [InlineData("Keycard holder case", null)]
    [InlineData("RFID keycard encryption device", null)]
    [InlineData("Vltor CASV KeyMod 6 inch rail", null)]
    [InlineData("Sliderkey Flash drive", null)]
    [InlineData("Gingy keychain", null)]
    [InlineData("Bolt", null)]
    public void The_name_rule_matches_whole_words_and_honours_the_exceptions(string title, string? expected)
    {
        Assert.Equal(expected, PageSkipRules.EvaluateStoredItem(title, usesExcludedTemplate: false));
        var infobox = WikiCatalogParser.ParseInfobox(Item);
        Assert.Equal(expected, PageSkipRules.Evaluate(title, "item", Item, infobox));
    }

    [Fact]
    public void The_key_infobox_excludes_a_page_whatever_its_name_and_the_exceptions_still_win()
    {
        var infobox = WikiCatalogParser.ParseInfobox(KeyBox);
        Assert.Equal(SkipReasons.Key, PageSkipRules.Evaluate("Dorm room 118", "item", KeyBox, infobox));
        Assert.Equal(SkipReasons.Key, PageSkipRules.EvaluateStoredItem("Dorm room 118", usesExcludedTemplate: true));
        Assert.Null(PageSkipRules.Evaluate("Key tool", "item", KeyBox, infobox));
    }

    [Fact]
    public void A_quest_is_never_skipped_for_mentioning_a_key()
    {
        const string quest = "{{Infobox quest\n|name = Find the key\n}}\n==Objectives==\n* Find the Factory key and the map";
        Assert.Null(PageSkipRules.Evaluate("Find the key", "quest", quest, WikiCatalogParser.ParseInfobox(quest)));
    }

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

    private async Task<Dictionary<long, bool>> ActiveAsync()
    {
        await using var db = _catalog.CreateDbContext();
        return await db.CatalogItems.AsNoTracking().ToDictionaryAsync(item => item.PageId, item => item.IsActive);
    }

    private async Task<Dictionary<long, WikiSkippedPage>> SkipsAsync()
    {
        await using var db = _catalog.CreateDbContext();
        return await db.WikiSkippedPages.AsNoTracking().ToDictionaryAsync(skip => skip.PageId);
    }

    private Task SyncAsync() => _importer.DiscoverAndImportNewPagesAsync(CancellationToken.None);

    [Fact]
    public async Task New_pages_are_skipped_with_the_reason_and_a_quest_about_a_key_is_imported()
    {
        List("Items", 1, "Bolt", Item);
        List("Items", 2, "Dorm room 118", KeyBox);
        List("Items", 3, "Car keys", Item);
        List("Items", 4, "Factory plan map", Item);
        List("Items", 5, "Key tool", Item);
        List("Quests", 6, "Find the key", "{{Infobox quest\n|name = Find the key\n}}\n==Objectives==\n* Find the Factory key");

        await SyncAsync();

        var skips = await SkipsAsync();
        Assert.Equal([2L, 3L, 4L], skips.Keys.Order());
        Assert.Equal(SkipReasons.Key, skips[2].Reason);
        Assert.Equal(SkipReasons.Key, skips[3].Reason);
        Assert.Equal(SkipReasons.Map, skips[4].Reason);
        Assert.Equal([1L, 5L], (await ActiveAsync()).Keys.Order());
        await using var db = _catalog.CreateDbContext();
        Assert.Equal(1, await db.QuestRecords.CountAsync(TestContext.Current.CancellationToken));
    }

    // The state of the live database and of the one made by the old code: keys and maps are tracked and active, with no
    // skip record and nothing stored about the infobox.
    private async Task SeedOldCatalogAsync()
    {
        List("Items", 1, "Bolt", Item);
        List("Items", 2, "Dorm room 118", KeyBox);
        List("Items", 3, "Car keys", Item);
        List("Items", 4, "Factory plan map", Item);
        List("Items", 5, "Key tool", Item);
        await using var db = _catalog.CreateDbContext();
        foreach (var (id, title) in new[] { (1L, "Bolt"), (2L, "Dorm room 118"), (3L, "Car keys"), (4L, "Factory plan map"), (5L, "Key tool") })
        {
            var source = new WikiSourcePage { PageId = id, Title = title, EntityKind = "item", ImportedRevisionId = 1, PendingRevisionId = id == 3 ? 2 : null };
            db.WikiSourcePages.Add(source);
            db.CatalogItems.Add(new CatalogItem { PageId = id, SourcePage = source, Name = title, CategoryKey = "item", IsActive = true });
        }

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Items_already_in_the_catalog_are_excluded_without_downloading_pages_and_two_syncs_agree()
    {
        await SeedOldCatalogAsync();

        await SyncAsync();

        Assert.Equal(0, _web.PageContentRequests);
        var active = await ActiveAsync();
        Assert.Equal([1L, 5L], active.Where(pair => pair.Value).Select(pair => pair.Key).Order());
        var skips = await SkipsAsync();
        Assert.Equal([2L, 3L, 4L], skips.Keys.Order());
        Assert.All(skips.Values, skip => Assert.Equal(PageSkipRules.Version, skip.RuleVersion));
        Assert.Equal(1, skips[2].RevisionId);
        await using (var db = _catalog.CreateDbContext())
        {
            Assert.Null((await db.WikiSourcePages.SingleAsync(page => page.PageId == 3, TestContext.Current.CancellationToken)).PendingRevisionId);
        }

        var stamps = skips.ToDictionary(pair => pair.Key, pair => pair.Value.SkippedAtUtc);
        await SyncAsync();

        Assert.Equal(0, _web.PageContentRequests);
        Assert.Equal(active, await ActiveAsync());
        var again = await SkipsAsync();
        Assert.Equal(stamps, again.ToDictionary(pair => pair.Key, pair => pair.Value.SkippedAtUtc));
    }

    [Fact]
    public async Task An_old_record_of_these_rules_is_renewed_locally_not_fetched()
    {
        await SeedOldCatalogAsync();
        await SyncAsync();
        await using (var db = _catalog.CreateDbContext())
        {
            await db.WikiSkippedPages.ExecuteUpdateAsync(set => set.SetProperty(skip => skip.RuleVersion, PageSkipRules.Version - 1), TestContext.Current.CancellationToken);
        }

        await SyncAsync();

        Assert.Equal(0, _web.PageContentRequests);
        Assert.All((await SkipsAsync()).Values, skip => Assert.Equal(PageSkipRules.Version, skip.RuleVersion));
    }

    [Fact]
    public async Task An_item_taken_off_the_rules_comes_back_on_the_next_sync()
    {
        await SeedOldCatalogAsync();
        await SyncAsync();
        Assert.False((await ActiveAsync())[2]);

        // The wiki page no longer uses the key infobox (page 2), and the map item is renamed in the stored catalog (4).
        _web.AddPage(2, "Dorm room 118", Item);
        _web.AddPage(99, "Another key page", KeyBox);
        await using (var db = _catalog.CreateDbContext())
        {
            await db.WikiSourcePages.Where(page => page.PageId == 4).ExecuteUpdateAsync(set => set.SetProperty(page => page.Title, "Factory plan"), TestContext.Current.CancellationToken);
        }

        await SyncAsync();

        var active = await ActiveAsync();
        Assert.True(active[2]);
        Assert.True(active[4]);
        Assert.False(active[3]);
        Assert.Equal([3L], (await SkipsAsync()).Keys);
        Assert.Equal(0, _web.PageContentRequests);
    }

    [Fact]
    public async Task An_empty_template_listing_changes_nothing()
    {
        await SeedOldCatalogAsync();
        await SyncAsync();
        _web.AddPage(2, "Dorm room 118", Item);

        await SyncAsync();

        Assert.Equal([2L, 3L, 4L], (await SkipsAsync()).Keys.Order());
        Assert.False((await ActiveAsync())[2]);
    }

    [Fact]
    public async Task A_failed_template_listing_changes_nothing()
    {
        await SeedOldCatalogAsync();
        await SyncAsync();
        _web.TemplateListingFails = true;

        await Assert.ThrowsAsync<HttpRequestException>(SyncAsync);

        Assert.Equal([2L, 3L, 4L], (await SkipsAsync()).Keys.Order());
        Assert.False((await ActiveAsync())[2]);
    }
}
