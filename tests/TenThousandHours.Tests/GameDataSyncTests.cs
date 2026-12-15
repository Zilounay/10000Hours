using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TenThousandHours.Data;
using TenThousandHours.Questions;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>
/// The hideout, craft, barter and trader feeds (T42), tested on small files cut from the real feeds of 2026-12-15
/// (tests/.../Fixtures). The names and IDs in the assertions are the ones in those files.
/// </summary>
public sealed class GameDataSyncTests
{
    private const string Prapor = "54cb50c76803fa8b248b4571";
    private const string Ragman = "5ac3b934156ae10c4430e83c";
    private const string Fence = "579dc571d53a0658a154fbec";
    private const string Lightkeeper = "638f541a29ffd1183d187f57";
    private const string Medstation = "5d484fcd654e7668ec2ec322";
    private const string Workbench = "5d484fda654e7600681d9315";

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".json");

    private static string Fixture(string name) => File.ReadAllText(FixturePath(name));

    /// <summary>
    /// The fixture feeds, parsed, with a matcher over a catalog that has every non-preset feed item. The catalog titles
    /// are made unique, so the match is by game item ID (some feed items share a wiki page).
    /// </summary>
    private sealed class World : IDisposable
    {
        private readonly Dictionary<string, JsonDocument> _documents = [];

        public World()
        {
            foreach (var name in new[] { "items", "hideout", "hideout_en", "crafts", "barters", "traders", "traders_en" })
            {
                _documents[name] = JsonDocument.Parse(Fixture(name));
            }

            Feed = TarkovFeedItems.Parse(Doc("items").GetProperty("data").GetProperty("items"));
            CatalogRefs = Feed.Items
                .Where(item => !item.IsPreset && item.WikiTitle is not null)
                .OrderBy(item => item.Id, StringComparer.Ordinal)
                .Select((item, index) => new CatalogItemRef(index + 1, item.Id, item.WikiTitle + " #" + item.Id, true))
                .ToArray();
            Matcher = FeedItemMatcher.Create(Feed, CatalogRefs);
        }

        public TarkovFeedItems Feed { get; }
        public IReadOnlyList<CatalogItemRef> CatalogRefs { get; }
        public FeedItemMatcher Matcher { get; }

        public JsonElement Doc(string name) => _documents[name].RootElement;

        public long PageOf(string feedItemId) => Matcher.PageIdFor(feedItemId)!.Value;

        public IReadOnlyList<QuizHideoutLevel> Hideout() =>
            TarkovGameDataSyncClient.ConvertHideout(Doc("hideout"), Doc("hideout_en"), Doc("traders_en"), Feed, Matcher);

        public IReadOnlyList<QuizCraft> Crafts() =>
            TarkovGameDataSyncClient.ConvertCrafts(Doc("crafts"), Doc("hideout"), Doc("hideout_en"), Feed, Matcher);

        public IReadOnlyList<QuizBarter> Barters() =>
            TarkovGameDataSyncClient.ConvertBarters(Doc("barters"), Doc("traders_en"), Feed, Matcher);

        public IReadOnlyList<QuizTraderLevel> Traders() =>
            TarkovGameDataSyncClient.ConvertTraderLevels(Doc("traders"), Doc("traders_en"));

        public void Dispose()
        {
            foreach (var document in _documents.Values)
            {
                document.Dispose();
            }
        }
    }

    // ---- Converting the feeds ----

    [Fact]
    public void Hideout_levels_keep_items_money_station_trader_and_skill_requirements_with_English_names()
    {
        using var world = new World();
        var levels = world.Hideout();

        var stationLevels = world.Doc("hideout").GetProperty("data").EnumerateObject()
            .Sum(station => station.Value.GetProperty("levels").GetArrayLength());
        Assert.Equal(stationLevels, levels.Count);

        // Gear Rack 1: Ragman level 2 (the trader name from traders_en), roubles split from the items.
        var gearRack = levels.Single(level => level.NormalizedName == "gear-rack" && level.Level == 1);
        Assert.Equal("Gear Rack", gearRack.Station);
        Assert.Equal(new TraderRequirement(Ragman, "Ragman", 2), Assert.Single(gearRack.Traders));
        Assert.Equal(new MoneyAmount("RUB", 300000), Assert.Single(gearRack.Money));
        Assert.DoesNotContain(gearRack.Items, item => item.FeedItemId == "5449016a4bdc2d6f028b456f");
        Assert.All(gearRack.Items, item => Assert.NotNull(item.PageId));

        // Library 1: a skill, with the name from hideout_en.
        var library = levels.Single(level => level.NormalizedName == "library" && level.Level == 1);
        Assert.Equal(new SkillRequirement("HideoutManagement", "Hideout Management", 5), Assert.Single(library.Skills));
        Assert.Equal(new MoneyAmount("RUB", 400000), Assert.Single(library.Money));

        // Dollars and euros.
        Assert.Equal(new MoneyAmount("USD", 25000), Assert.Single(levels.Single(level => level.NormalizedName == "air-filtering-unit").Money));
        Assert.Equal(new MoneyAmount("EUR", 25000), Assert.Single(levels.Single(level => level.NormalizedName == "solar-power").Money));

        // Medstation 2 needs another station level, by its English name, and the skill Health 2.
        var medstation = levels.Single(level => level.StationId == Medstation && level.Level == 2);
        Assert.All(medstation.Stations, requirement => Assert.False(string.IsNullOrEmpty(requirement.Station)));
        Assert.Contains(medstation.Skills, skill => skill is { Skill: "Health", SkillName: "Health", Level: 2 });

        // Items keep the feed's order, the count and "found in raid".
        var withRaid = levels.SelectMany(level => level.Items).Where(item => item.FoundInRaid).ToList();
        Assert.NotEmpty(withRaid);
        Assert.All(levels.SelectMany(level => level.Items), item => Assert.True(item.Count >= 1));

        // The first three levels of the Defective Wall need nothing at all.
        Assert.All(
            levels.Where(level => level.NormalizedName == "defective-wall" && level.Level <= 3),
            level => Assert.Empty(level.Items.Concat<object>(level.Money).Concat(level.Traders).Concat(level.Skills)));
    }

    [Fact]
    public void Crafts_keep_tools_fractions_presets_editions_quest_items_and_crafts_without_inputs()
    {
        using var world = new World();
        var crafts = world.Crafts();
        Assert.Equal(10, crafts.Count);

        // A tool and a functional item are both "not used up"; the product is a count of 1.
        var gasMaskFilter = crafts.Single(craft => craft.Id == "5e1330dca0f0f8773c069c99");
        Assert.Equal(["5d484fba654e7600691aadf7"], [gasMaskFilter.StationId]);
        Assert.Equal(("Lavatory", 1, 120), (gasMaskFilter.Station, gasMaskFilter.Level, gasMaskFilter.DurationSeconds));
        Assert.Equal([false, true], gasMaskFilter.Items.Select(item => item.Tool));
        Assert.Equal(1, gasMaskFilter.Product.Count);
        Assert.Equal(world.PageOf(gasMaskFilter.Product.FeedItemId), gasMaskFilter.Product.PageId);

        var weaponParts = crafts.Single(craft => craft.Id == "5de021b30f6d581e965bcde7");
        Assert.Equal([true, true], weaponParts.Items.Select(item => item.Tool));
        Assert.Equal(5, weaponParts.Product.Count);

        // A fraction stays a fraction: the water filter needs 0.66 of a filter.
        Assert.Equal(0.66, crafts.Single(craft => craft.Id == "5d5589c1f934db045e6c5492").Items.Single().Count);

        // A preset product is the page of its base weapon, and the feed ID of the preset is kept.
        var preset = crafts.Single(craft => craft.Id == "5d78dbfb65aebb016d20b6f3");
        Assert.True(preset.Product.IsPreset);
        Assert.Equal("5d78dbfb65aebb016d20b6f3".Length, preset.Id.Length);
        var presetJson = world.Feed.Get(preset.Product.FeedItemId)!.Json;
        var baseItem = presetJson.GetProperty("properties").GetProperty("baseItem").GetString()!;
        Assert.Equal(world.PageOf(baseItem), preset.Product.PageId);
        Assert.DoesNotContain(world.CatalogRefs, item => item.GameItemId == preset.Product.FeedItemId);

        // No inputs (the Bitcoin Farm), an edition-only craft, a craft with a quest item, one a quest unlocks.
        Assert.Empty(crafts.Single(craft => craft.Id == "5d5c205bd582a50d042a3c0e").Items);
        Assert.Equal(["edge_of_darkness", "eod_tue_edition"], crafts.Single(craft => craft.Id == "66509e8c9398c9c9e10a31bb").GameEditions);
        Assert.Equal(["68e7d35483bb1cc4ac02d8c7"], crafts.Single(craft => craft.Id == "690a89f3f986495a06051d5b").QuestItemIds);
        Assert.Equal("5a27bc1586f7741f6d40fa2f", crafts.Single(craft => craft.Id == "655b457c9db22d43ab42b706").TaskUnlock);

        // The same product with two recipes: both are there, one with an edition.
        var stimulants = crafts.Where(craft => craft.Product.FeedItemId == crafts.Single(c => c.Id == "66509e8c9398c9c9e10a31bb").Product.FeedItemId);
        Assert.Equal(2, stimulants.Count());
        Assert.All(crafts, craft => Assert.Equal(craft.Station, world.Doc("hideout_en").GetProperty("data")
            .GetProperty(world.Doc("hideout").GetProperty("data").GetProperty(craft.StationId).GetProperty("name").GetString()!).GetString()));
    }

    [Fact]
    public void Barters_keep_level_limit_quest_dogtag_level_and_presets_and_still_hold_the_Ref_barters()
    {
        using var world = new World();
        var barters = world.Barters();
        Assert.Equal(10, barters.Count);

        // Ref (GP coins) is stored: it is only left out when the catalog is loaded.
        Assert.Equal(2, barters.Count(barter => barter.Trader == "Ref"));

        var simple = barters.Single(barter => barter.Id == "6b206af9bdbc9363de0f2dcc8");
        Assert.Equal(("Mechanic", 2, 10), (simple.Trader, simple.Level, simple.BuyLimit));
        Assert.Equal(2, Assert.Single(simple.Items).Count);
        Assert.Null(simple.TaskUnlock);

        Assert.Equal("639670029113f06a7c3b2377", barters.Single(barter => barter.Id == "6b206affbdbc9363de0f309d8").TaskUnlock);

        // The dogtag level is the item's own minimum level, not the trader level.
        var dogtags = barters.Single(barter => barter.Id == "6b206b59bdbc9363de0f5d888");
        Assert.Equal(3, dogtags.Level);
        Assert.Equal([39, 10], dogtags.Items.Select(item => item.MinLevel));

        // A weapon or helmet preset on offer maps to the base item's page.
        var helmet = barters.Single(barter => barter.Id == "6b206b37bdbc9363de0f4bc25");
        Assert.True(helmet.Offer.IsPreset);
        var baseItem = world.Feed.Get(helmet.Offer.FeedItemId)!.Json.GetProperty("properties").GetProperty("baseItem").GetString()!;
        Assert.Equal(world.PageOf(baseItem), helmet.Offer.PageId);
        Assert.Equal("Ragman", helmet.Trader);
    }

    [Fact]
    public void Trader_levels_have_reputation_and_player_level_and_no_money()
    {
        using var world = new World();
        var levels = world.Traders();

        var prapor = levels.Where(level => level.TraderId == Prapor).ToList();
        Assert.Equal([1, 2, 3, 4], prapor.Select(level => level.Level));
        Assert.All(prapor, level => Assert.Equal(4, level.TraderLevelCount));
        Assert.Equal(("Prapor", 6, 0.7), (prapor[1].Trader, prapor[1].RequiredPlayerLevel, prapor[1].RequiredReputation));
        Assert.Equal((21, 2.7), (prapor[2].RequiredPlayerLevel, prapor[2].RequiredReputation));
        Assert.Equal((36, 7.9), (prapor[3].RequiredPlayerLevel, prapor[3].RequiredReputation));

        // Fence starts at level 0 and has three levels; Lightkeeper has one. Both are stored, questions choose.
        Assert.Equal([0, 1, 2], levels.Where(level => level.TraderId == Fence).Select(level => level.Level));
        Assert.Equal(3, levels.First(level => level.TraderId == Fence).TraderLevelCount);
        Assert.Equal(1, Assert.Single(levels, level => level.TraderId == Lightkeeper).TraderLevelCount);
        Assert.Equal(7, levels.Select(level => level.TraderId).Distinct().Count());
    }

    [Fact]
    public void A_record_survives_the_trip_through_its_stored_json()
    {
        using var world = new World();
        var craft = world.Crafts().Single(craft => craft.Id == "5d78dbfb65aebb016d20b6f3");
        var back = GameDataJson.Deserialize<QuizCraft>(GameDataJson.Serialize(craft));
        Assert.Equal(craft.Product, back.Product);
        Assert.Equal(craft.Items, back.Items);
        Assert.Equal((craft.Id, craft.Station, craft.Level, craft.DurationSeconds), (back.Id, back.Station, back.Level, back.DurationSeconds));
        Assert.False(back.Usable);
    }

    // ---- Sync: the feeds as stored rows ----

    private sealed class Feeds : HttpMessageHandler, IHttpClientFactory
    {
        public HashSet<string> Failing { get; } = [];
        public Dictionary<string, string> Bodies { get; } = [];

        public HttpClient CreateClient(string name) =>
            new(this, disposeHandler: false) { BaseAddress = new Uri("https://json.tarkov.dev/") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var file = request.RequestUri!.AbsolutePath.Split('/').Last();
            if (Failing.Contains(file))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Bodies.TryGetValue(file, out var body) ? body : Fixture(file), Encoding.UTF8, "application/json")
            });
        }
    }

    /// <summary>A catalog with an active item for every non-preset feed item, matched by game item ID.</summary>
    private static async Task<TestCatalog> CatalogWithItemsAsync(Action<TestCatalog>? before = null)
    {
        using var world = new World();
        var catalog = new TestCatalog();
        before?.Invoke(catalog);
        foreach (var item in world.CatalogRefs)
        {
            catalog.Add("Barter item", item.Title).GameItemId = item.GameItemId;
        }

        await catalog.SaveAsync(TestContext.Current.CancellationToken);
        return catalog;
    }

    private static TarkovGameDataSyncClient CreateClient(TestCatalog catalog, Feeds feeds, out TarkovFeedSource source)
    {
        // A new feed source per run: it keeps a downloaded file for the rest of its run.
        source = new TarkovFeedSource(feeds);
        return new TarkovGameDataSyncClient(
            source, catalog, TestCatalog.CreateGenerator(catalog), NullLogger<TarkovGameDataSyncClient>.Instance);
    }

    private static async Task<Dictionary<string, int>> CountsAsync(TestCatalog catalog)
    {
        await using var db = catalog.CreateDbContext();
        var rows = await db.FeedRecords.AsNoTracking().Select(record => record.Kind).ToListAsync(TestContext.Current.CancellationToken);
        return rows.GroupBy(kind => kind).ToDictionary(group => group.Key, group => group.Count());
    }

    [Fact]
    public async Task A_sync_stores_every_record_of_the_four_feeds_and_the_catalog_loads_them()
    {
        await using var catalog = await CatalogWithItemsAsync();
        var feeds = new Feeds();
        var client = CreateClient(catalog, feeds, out var source);
        using var _ = source;
        var token = TestContext.Current.CancellationToken;

        await client.SyncAsync(token);

        var counts = await CountsAsync(catalog);
        using var world = new World();
        Assert.Equal(world.Hideout().Count, counts[FeedRecordKinds.HideoutLevel]);
        Assert.Equal(10, counts[FeedRecordKinds.Craft]);
        Assert.Equal(10, counts[FeedRecordKinds.Barter]);
        Assert.Equal(world.Traders().Count, counts[FeedRecordKinds.TraderLevel]);

        var loaded = await QuestionCatalog.LoadAsync(catalog);
        Assert.Equal(counts[FeedRecordKinds.HideoutLevel], loaded.HideoutLevels.Count);
        Assert.Equal(10, loaded.Crafts.Count);
        Assert.Equal(world.Traders().Count, loaded.TraderLevels.Count);
        // Ref is left out when the catalog is loaded, not when it is stored.
        Assert.Equal(8, loaded.Barters.Count);
        Assert.DoesNotContain(loaded.Barters, barter => barter.Trader == "Ref");
        // Every feed item has a catalog item here, so everything is usable.
        Assert.All(loaded.HideoutLevels, level => Assert.True(level.Usable));
        Assert.All(loaded.Crafts, craft => Assert.True(craft.Usable));
        Assert.All(loaded.Barters, barter => Assert.True(barter.Usable));
    }

    [Fact]
    public async Task A_failed_or_empty_feed_keeps_the_stored_rows_of_its_kind_and_the_other_kinds_still_sync()
    {
        await using var catalog = await CatalogWithItemsAsync(catalog =>
        {
            catalog.AddCraft(new QuizCraft("old-craft", "s", "Station", 1, 60, [], new RecipeItem("x", null, 1), [], null, []));
            catalog.AddBarter(new QuizBarter("old-barter", "t", "Prapor", 1, [], new RecipeItem("x", null, 1), null, null));
        });
        var feeds = new Feeds();
        feeds.Failing.Add("crafts");
        feeds.Bodies["barters"] = """{"data":[]}""";
        var client = CreateClient(catalog, feeds, out var source);
        using var _ = source;
        var token = TestContext.Current.CancellationToken;

        // The crafts feed is down and the barters feed is empty: both keep their old row, the failures are reported.
        var failure = await Assert.ThrowsAsync<AggregateException>(() => client.SyncAsync(token));
        Assert.Equal(2, failure.InnerExceptions.Count);
        await using (var db = catalog.CreateDbContext())
        {
            Assert.Equal(["old-craft"], await db.FeedRecords.Where(record => record.Kind == FeedRecordKinds.Craft)
                .Select(record => record.Key).ToListAsync(token));
            Assert.Equal(["old-barter"], await db.FeedRecords.Where(record => record.Kind == FeedRecordKinds.Barter)
                .Select(record => record.Key).ToListAsync(token));
        }

        // The hideout and the traders were not held up by them.
        var counts = await CountsAsync(catalog);
        Assert.True(counts[FeedRecordKinds.HideoutLevel] > 0);
        Assert.True(counts[FeedRecordKinds.TraderLevel] > 0);

        // A good run replaces the old rows as a whole.
        feeds.Failing.Clear();
        feeds.Bodies.Clear();
        var next = CreateClient(catalog, feeds, out var nextSource);
        using var _2 = nextSource;
        await next.SyncAsync(token);
        await using (var db = catalog.CreateDbContext())
        {
            Assert.DoesNotContain("old-craft", await db.FeedRecords.Select(record => record.Key).ToListAsync(token));
            Assert.DoesNotContain("old-barter", await db.FeedRecords.Select(record => record.Key).ToListAsync(token));
        }

        Assert.Equal(10, (await CountsAsync(catalog))[FeedRecordKinds.Craft]);
    }

    [Fact]
    public async Task A_down_items_feed_stops_the_whole_sync_and_keeps_everything()
    {
        await using var catalog = await CatalogWithItemsAsync(catalog =>
            catalog.AddTraderLevel(new QuizTraderLevel("t", "Prapor", 2, 4, 6, 0.7)));
        var feeds = new Feeds();
        feeds.Failing.Add("items");
        var client = CreateClient(catalog, feeds, out var source);
        using var _ = source;

        await Assert.ThrowsAsync<HttpRequestException>(() => client.SyncAsync(TestContext.Current.CancellationToken));

        Assert.Equal(1, (await CountsAsync(catalog))[FeedRecordKinds.TraderLevel]);
    }

    [Fact]
    public async Task A_failed_game_data_download_is_only_a_warning_in_a_sync()
    {
        var token = TestContext.Current.CancellationToken;

        // A failure is swallowed (the caller logs a warning), so prices, images and the rest still sync.
        await CatalogSyncJob.TrySyncGameDataAsync(_ => throw new HttpRequestException("The feed is down."), NullLogger.Instance, token);
        await CatalogSyncJob.TrySyncGameDataAsync(_ => throw new TaskCanceledException("timeout"), NullLogger.Instance, token);

        // A cancelled run still stops.
        await Assert.ThrowsAsync<OperationCanceledException>(() => CatalogSyncJob.TrySyncGameDataAsync(
            _ => throw new OperationCanceledException(), NullLogger.Instance, new CancellationToken(canceled: true)));
    }

    // ---- Usable ----

    [Fact]
    public async Task A_record_is_not_usable_when_an_item_has_no_active_catalog_item_in_use()
    {
        await using var catalog = new TestCatalog();
        var gun = catalog.Add("Assault rifle", "Gun");
        var part = catalog.Add("Barter item", "Part");
        var inactive = catalog.Add("Barter item", "Gone");
        inactive.IsActive = false;
        var note = catalog.Add("Quest item", "A quest thing");
        RecipeItem Item(string id, long? page, bool preset = false) => new(id, page, 1, preset);

        catalog.AddCraft(Craft("ok", Item("a", part.PageId), Item("b", gun.PageId, preset: true)));
        catalog.AddCraft(Craft("unmatched", Item("a", part.PageId), Item("c", null)));
        catalog.AddCraft(Craft("inactive", Item("a", inactive.PageId), Item("b", gun.PageId)));
        catalog.AddCraft(Craft("never-used", Item("a", note.PageId), Item("b", gun.PageId)));
        catalog.AddCraft(Craft("unknown-page", Item("a", 9999), Item("b", gun.PageId)));
        catalog.AddHideoutLevel(new QuizHideoutLevel(
            "s", "Station", "station", 1, [Item("a", part.PageId), Item("c", null)], [new MoneyAmount("RUB", 1)], [], [], []));
        catalog.AddHideoutLevel(new QuizHideoutLevel("s", "Station", "station", 2, [], [new MoneyAmount("RUB", 1)], [], [], []));
        catalog.AddBarter(new QuizBarter("b1", "t", "Prapor", 1, [Item("a", part.PageId)], Item("b", gun.PageId), null, null));
        catalog.AddBarter(new QuizBarter("b2", "t", "Prapor", 1, [Item("a", part.PageId)], Item("c", null), null, null));
        catalog.AddBarter(new QuizBarter("b3", "r", "Ref", 1, [Item("a", part.PageId)], Item("b", gun.PageId), null, null));
        await catalog.SaveAsync(TestContext.Current.CancellationToken);

        var loaded = await QuestionCatalog.LoadAsync(catalog);

        // Nothing is dropped: the invalid-craft check needs every craft. Only the flag differs.
        Assert.Equal(5, loaded.Crafts.Count);
        Assert.Equal(
            ["ok"],
            loaded.Crafts.Where(craft => craft.Usable).Select(craft => craft.Id));
        Assert.Equal([2], loaded.HideoutLevels.Where(level => level.Usable).Select(level => level.Level));
        Assert.Equal(2, loaded.HideoutLevels.Count);
        Assert.Equal(["b1", "b2"], loaded.Barters.Select(barter => barter.Id));
        Assert.Equal(["b1"], loaded.Barters.Where(barter => barter.Usable).Select(barter => barter.Id));
    }

    private static QuizCraft Craft(string id, RecipeItem input, RecipeItem product) =>
        new(id, "s", "Station", 1, 60, [input], product, [], null, []);
}
