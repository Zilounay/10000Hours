using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TenThousandHours.Data;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>The popularity score, the tiers and the overrides (T25).</summary>
public sealed class PopularityRankingTests
{
    private static PopularityInput Input(
        long id,
        double? offers,
        string type = "Assault rifle",
        double quests = 0,
        int presets = 0,
        bool sold = false,
        PopularityTier? previous = null,
        string? name = null) =>
        new(id, name ?? $"Item {id}", type, offers, sold, new ItemUses(quests, 0, 0, 0, presets), previous);

    private static string Tiers(IEnumerable<PopularityInput> inputs, PopularityOverrides? overrides = null)
    {
        var results = PopularityRanking.Rank(inputs, overrides ?? PopularityOverrides.None);
        return string.Concat(results.OrderBy(pair => pair.Key).Select(pair => pair.Value.Tier.ToString()[0]));
    }

    [Fact]
    public void Every_signal_raises_the_score()
    {
        double Score(PopularityInput input) => PopularityRanking.Score(input, typicalOffers: 7);

        var plain = Score(Input(1, offers: 3));
        Assert.True(Score(Input(1, offers: 30)) > plain);
        Assert.True(Score(Input(1, offers: 3, quests: 1)) > plain);
        Assert.True(Score(Input(1, offers: 3, presets: 1)) > plain);
        Assert.True(Score(Input(1, offers: 3, sold: true)) > plain);
        foreach (var uses in new[] { new ItemUses(0, 1, 0, 0, 0), new(0, 0, 1, 0, 0), new(0, 0, 0, 1, 0) })
        {
            Assert.True(Score(Input(1, offers: 3) with { Uses = uses }) > plain);
        }
    }

    [Fact]
    public void An_item_that_is_never_on_the_flea_market_gets_the_typical_offers_only_when_it_is_used()
    {
        Assert.Equal(PopularityRanking.Score(Input(1, offers: 7, quests: 2), 7), PopularityRanking.Score(Input(1, offers: null, quests: 2), 7));
        // In no more than a list of "any of 100 helmets", or on the wiki only.
        Assert.True(PopularityRanking.Score(Input(1, offers: null, quests: 0.01), 7) < 0.1);
        Assert.Equal(0, PopularityRanking.Score(Input(1, offers: null), 7));
    }

    [Fact]
    public void Items_are_ranked_within_their_type_and_the_type_counts_too()
    {
        // The same numbers: most rifles are known, most gas blocks are not.
        var offers = Enumerable.Range(1, 20).Select(number => (double)number * number).ToArray();
        var rifles = Tiers(offers.Select((value, index) => Input(index, value)));
        var gasBlocks = Tiers(offers.Select((value, index) => Input(index, value, "Gas block")));
        Assert.Equal("OOFFFFFKKKKKKKKKKKKK", rifles);
        Assert.Equal("OOOOOOOOOOOOFFFFFFKK", gasBlocks);

        // Ten popular gas blocks do not push a rifle down.
        var mixed = offers.Select((value, index) => Input(index, value))
            .Concat(Enumerable.Range(100, 10).Select(id => Input(id, 10_000, "Gas block")));
        Assert.StartsWith(rifles, Tiers(mixed));
    }

    [Fact]
    public void An_item_without_any_signal_is_obscure_whatever_its_type() =>
        Assert.Equal("KKKKKO", Tiers(
            [.. Enumerable.Range(1, 5).Select(id => Input(id, 10 * id, "Medkit")), Input(6, offers: null, "Medkit")]));

    [Fact]
    public void Equal_scores_stay_together_on_the_side_with_most_of_them()
    {
        // 40% known and 35% familiar of 20 rounds: the second border falls after the 15th.
        var tail = Tiers(Enumerable.Range(1, 20).Select(id => Input(id, id <= 13 ? 100 - id : 1, "Round")));
        Assert.Equal("KKKKKKKKFFFFFOOOOOOO", tail);
        var mostlyInside = Tiers(Enumerable.Range(1, 20).Select(id => Input(id, id <= 9 ? 100 - id : id <= 17 ? 5 : 1, "Round")));
        Assert.Equal("KKKKKKKKFFFFFFFFFOOO", mostlyInside);
    }

    [Fact]
    public void Colour_variants_share_one_place_and_one_tier()
    {
        var results = PopularityRanking.Rank(
            [
                Input(1, 100, "Backpack", name: "Big pack (Black)"),
                Input(2, 0, "Backpack", name: "Big pack (MultiCam)"),
                Input(3, 50, "Backpack", name: "Middle pack"),
                Input(4, 20, "Backpack", name: "Small pack"),
                Input(5, 2, "Backpack", name: "Old pack")
            ],
            PopularityOverrides.None);
        Assert.Equal(PopularityTier.Known, results[1].Tier);
        Assert.Equal(results[1], results[2]);
        Assert.Equal([PopularityTier.Known, PopularityTier.Familiar, PopularityTier.Obscure], [results[3].Tier, results[4].Tier, results[5].Tier]);
    }

    [Theory]
    [InlineData(null, 5.01, PopularityTier.Known)]
    [InlineData(null, 4.99, PopularityTier.Familiar)]
    [InlineData(null, 2.99, PopularityTier.Obscure)]
    // Just past a border: the stored tier stays.
    [InlineData(PopularityTier.Known, 4.5, PopularityTier.Known)]
    [InlineData(PopularityTier.Familiar, 5.5, PopularityTier.Familiar)]
    [InlineData(PopularityTier.Familiar, 2.5, PopularityTier.Familiar)]
    [InlineData(PopularityTier.Obscure, 3.5, PopularityTier.Obscure)]
    // Clearly past it.
    [InlineData(PopularityTier.Known, 4.3, PopularityTier.Familiar)]
    [InlineData(PopularityTier.Familiar, 5.7, PopularityTier.Known)]
    [InlineData(PopularityTier.Familiar, 2.3, PopularityTier.Obscure)]
    [InlineData(PopularityTier.Obscure, 3.7, PopularityTier.Familiar)]
    [InlineData(PopularityTier.Obscure, 9, PopularityTier.Known)]
    [InlineData(PopularityTier.Known, 1, PopularityTier.Obscure)]
    public void A_tier_changes_only_when_the_score_clearly_crosses_the_border(
        PopularityTier? previous, double score, PopularityTier expected) =>
        Assert.Equal(expected, PopularityRanking.TierOf(score, knownBorder: 5, familiarBorder: 3, previous));

    [Fact]
    public void A_change_of_a_few_offers_between_two_syncs_changes_no_tier()
    {
        var first = Enumerable.Range(1, 40).Select(id => Input(id, 5 + id, "Round")).ToArray();
        var tiers = PopularityRanking.Rank(first, PopularityOverrides.None);
        var random = new Random(1);
        var second = first
            .Select(input => input with
            {
                FleaOffers = Math.Round(input.FleaOffers!.Value * (0.85 + 0.3 * random.NextDouble())),
                Previous = tiers[input.PageId].Tier
            })
            .ToArray();
        var after = PopularityRanking.Rank(second, PopularityOverrides.None);
        Assert.All(after, pair => Assert.Equal(tiers[pair.Key].Tier, pair.Value.Tier));
        // Without the stored tiers some would have moved.
        var fresh = PopularityRanking.Rank(second.Select(input => input with { Previous = null }), PopularityOverrides.None);
        Assert.Contains(fresh, pair => tiers[pair.Key].Tier != pair.Value.Tier);
    }

    [Fact]
    public void An_override_always_wins()
    {
        var overrides = PopularityOverrides.Parse("""
            {
              // Corrected by hand.
              "items": { "item 1": "obscure", "Big pack (Black)": "known" },
              "patterns": { "* pack*": "familiar", "Toy *": "Obscure", }
            }
            """);
        Assert.Equal(PopularityTier.Obscure, overrides.For("Item 1"));
        Assert.Equal(PopularityTier.Known, overrides.For("Big pack (Black)"));
        // The name also counts for the other colours, and goes before a pattern.
        Assert.Equal(PopularityTier.Known, overrides.For("Big pack (MultiCam)"));
        Assert.Equal(PopularityTier.Familiar, overrides.For("Small pack (Tan)"));
        Assert.Equal(PopularityTier.Obscure, overrides.For("TOY gun"));
        Assert.Null(overrides.For("A toy gun"));
        Assert.Equal(["Big pack (Black)", "Toy *"], overrides.FindUnused(["Item 1", "Small pack (Tan)"]));

        // Against the score, against the margin, and for an item with nothing in the feeds.
        Assert.Equal("OK", Tiers(
            [Input(1, 1_000, previous: PopularityTier.Known), Input(2, null, name: "Big pack (Black)")], overrides));
    }

    [Theory]
    [InlineData("""{ "items": { "M4A1": "famous" } }""")]
    [InlineData("""{ "items": { "M4A1": 1 } }""")]
    [InlineData("""{ "M4A1": "known" }""")]
    [InlineData("""[]""")]
    public void A_mistake_in_the_overrides_is_an_error_and_not_ignored(string json) =>
        Assert.Throws<InvalidDataException>(() => PopularityOverrides.Parse(json));

    [Fact]
    public void The_overrides_file_in_the_repo_is_valid()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "src", "TenThousandHours.Generator")))
        {
            folder = folder.Parent;
        }

        Assert.NotNull(folder);
        PopularityOverrides.Load(
            Path.Combine(folder.FullName, "src", "TenThousandHours.Generator", PopularityOverrides.FileName));
    }
}

/// <summary>Counting the uses in the feeds, and storing the tiers.</summary>
public sealed class PopularitySyncTests : IAsyncDisposable
{
    private readonly TestCatalog _catalog = new();
    private readonly PopularityFeed _web = new();

    public ValueTask DisposeAsync() => _catalog.DisposeAsync();

    /// <summary>The five feeds, small. A path in <see cref="Broken"/> answers with that text, or fails when it is null.</summary>
    private sealed class PopularityFeed : HttpMessageHandler, IHttpClientFactory
    {
        public const string Items = """
            {"data":{"items":{
              "gun":{"types":["gun"],"lastOfferCount":40,"wikiLink":"https://x/wiki/Good_rifle"},
              "gun-preset":{"types":["preset"],"properties":{"baseItem":"gun"},"containsItems":[{"item":"gun"},{"item":"grip"}]},
              "gun2":{"types":["gun"],"lastOfferCount":9,"wikiLink":"https://x/wiki/Second_rifle"},
              "gun3":{"types":["gun"],"lastOfferCount":3,"wikiLink":"https://x/wiki/Third_rifle"},
              "gun4":{"types":["gun"],"lastOfferCount":1,"wikiLink":"https://x/wiki/Fourth_rifle"},
              "grip":{"types":["mods"],"lastOfferCount":5,"wikiLink":"https://x/wiki/Grip","buyFromTrader":[{"trader":"t1","price":1}]},
              "round":{"types":["ammo"],"lastOfferCount":null,"wikiLink":"https://x/wiki/Round"},
              "box":{"types":["ammoBox"],"lastOfferCount":1,"containsItems":[{"item":"round","count":30}]},
              "poster":{"types":["barter"],"lastOfferCount":90,"wikiLink":"https://x/wiki/Girl_poster"}
            }}}
            """;

        public const string Tasks = """
            {"data":{"tasks":{
              "q1":{"objectives":[
                  {"type":"shoot","usingWeapon":[{"item":"gun"},{"item":"gun2"}],"usingWeaponMods":[["grip"]]},
                  {"type":"giveItem","items":["gun"]},
                  {"type":"visit","items":null}],
                "finishRewards":{"items":[{"item":"box","count":1}]}},
              "q2":{"objectives":[{"type":"buildWeapon","item":"gun","containsAll":["grip"]}],
                "startRewards":{"items":[{"item":"gun-preset"}]},"finishRewards":null}
            }}}
            """;

        public const string Barters = """{"data":[{"requiredItems":[{"item":"grip"},{"item":"grip"}],"offeredItem":{"item":"gun-preset"}}]}""";
        public const string Crafts = """{"data":[{"requiredItems":[{"item":"gun2"}],"productItem":{"item":"round"}}]}""";
        public const string Hideout = """
            {"data":{"s1":{"levels":[{"itemRequirements":[{"item":"grip"}]},{"itemRequirements":[{"item":"grip"}]},{"itemRequirements":[]}]}}}
            """;

        public Dictionary<string, string?> Broken { get; } = [];

        public List<string> Requests { get; } = [];

        public HttpClient CreateClient(string name) =>
            new(this, disposeHandler: false) { BaseAddress = new Uri("https://json.tarkov.dev/") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath.Split('/')[^1];
            Requests.Add(path);
            var json = Broken.TryGetValue(path, out var broken)
                ? broken
                : path switch
                {
                    "items" => Items,
                    "tasks" => Tasks,
                    "barters" => Barters,
                    "crafts" => Crafts,
                    "hideout" => Hideout,
                    _ => null
                };
            return Task.FromResult(json is null
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
        }
    }

    private async Task SyncAsync(PopularityOverrides? overrides = null)
    {
        using var feedSource = new TarkovFeedSource(_web);
        await new PopularitySync(
                feedSource, _catalog, overrides ?? PopularityOverrides.None, TestCatalog.CreateGenerator(_catalog),
                NullLogger<PopularitySync>.Instance)
            .SyncAsync(TestContext.Current.CancellationToken);
    }

    private async Task<Dictionary<string, PopularityTier?>> ReadTiersAsync()
    {
        await using var db = _catalog.CreateDbContext();
        return await db.CatalogItems.ToDictionaryAsync(
            item => item.Name, item => item.PopularityTier, TestContext.Current.CancellationToken);
    }

    private async Task AddItemsAsync(PopularityTier? stored = null)
    {
        _catalog.Add("Assault rifle", "Renamed on the wiki").GameItemId = "gun";
        _catalog.Add("Assault rifle", "Second rifle").GameItemId = "outdated-id";
        _catalog.Add("Assault rifle", "Third rifle");
        _catalog.Add("Assault rifle", "Fourth rifle");
        _catalog.Add("Foregrip", "Grip");
        _catalog.Add("Poster", "Girl poster");
        var removed = _catalog.Add("Assault rifle", "Old rifle");
        removed.IsActive = false;
        await _catalog.SaveAsync(TestContext.Current.CancellationToken);
        await using var db = _catalog.CreateDbContext();
        await db.CatalogItems.ExecuteUpdateAsync(
            set => set.SetProperty(item => item.PopularityTier, stored), TestContext.Current.CancellationToken);
    }

    private static FeedUsage CreateUsage()
    {
        static JsonElement Root(string json) => JsonDocument.Parse(json).RootElement;
        return FeedUsage.Create(
            TarkovFeedItems.Parse(Root(PopularityFeed.Items).GetProperty("data").GetProperty("items")),
            Root(PopularityFeed.Tasks), Root(PopularityFeed.Barters), Root(PopularityFeed.Crafts), Root(PopularityFeed.Hideout));
    }

    [Fact]
    public void Uses_are_counted_for_the_item_behind_a_preset_or_an_ammo_box()
    {
        var usage = CreateUsage();
        // q1 needs it (and lists it as one of two weapons), q2 builds it and gives its preset; the barter gives the preset.
        Assert.Equal(new ItemUses(2, 1, 0, 0, 1), usage.For("gun"));
        Assert.Equal(new ItemUses(0.5, 0, 1, 0, 0), usage.For("gun2"));
        Assert.Equal(new ItemUses(2, 1, 0, 2, 1), usage.For("grip"));
        Assert.Equal(new ItemUses(1, 0, 1, 0, 0), usage.For("round"));
        Assert.Equal(ItemUses.None, usage.For("gun-preset"));
        Assert.Equal(ItemUses.None, usage.For("unknown"));
    }

    [Fact]
    public async Task The_first_sync_stores_a_tier_for_every_used_item()
    {
        await AddItemsAsync();
        await SyncAsync();

        var tiers = await ReadTiersAsync();
        // Found by its ID, and the next ones by the page title.
        Assert.Equal(PopularityTier.Known, tiers["Renamed on the wiki"]);
        Assert.Equal(PopularityTier.Known, tiers["Second rifle"]);
        Assert.Equal(PopularityTier.Known, tiers["Third rifle"]);
        Assert.Equal(PopularityTier.Familiar, tiers["Fourth rifle"]);
        Assert.NotNull(tiers["Grip"]);
        // A never-used type and an inactive item are not judged.
        Assert.Null(tiers["Girl poster"]);
        Assert.Null(tiers["Old rifle"]);
        Assert.Equal(["barters", "crafts", "hideout", "items", "tasks"], _web.Requests.Order());
    }

    [Fact]
    public async Task An_override_is_stored_as_the_tier()
    {
        await AddItemsAsync();
        await SyncAsync(PopularityOverrides.Parse("""{ "items": { "Renamed on the wiki": "obscure" }, "patterns": { "Fourth*": "known" } }"""));

        var tiers = await ReadTiersAsync();
        Assert.Equal(PopularityTier.Obscure, tiers["Renamed on the wiki"]);
        Assert.Equal(PopularityTier.Known, tiers["Fourth rifle"]);
    }

    [Theory]
    [InlineData("items", null)]
    [InlineData("tasks", null)]
    [InlineData("barters", null)]
    [InlineData("crafts", null)]
    [InlineData("hideout", null)]
    [InlineData("barters", """{"data":[]}""")]
    [InlineData("crafts", """{"data":null}""")]
    [InlineData("hideout", "not json")]
    // Nothing on the flea market, as after a wipe.
    [InlineData("items", """{"data":{"items":{"gun":{"types":["gun"],"lastOfferCount":0,"wikiLink":"https://x/wiki/Third_rifle"}}}}""")]
    public async Task A_failed_or_empty_feed_keeps_the_stored_tiers_and_is_only_a_warning(string path, string? answer)
    {
        await AddItemsAsync(PopularityTier.Obscure);
        _web.Broken[path] = answer;
        var logger = new WarningLogger();

        await CatalogSyncJob.TrySyncPopularityAsync(_ => SyncAsync(), logger, TestContext.Current.CancellationToken);

        Assert.Equal(LogLevel.Warning, Assert.Single(logger.Levels));
        Assert.All((await ReadTiersAsync()).Values, tier => Assert.Equal(PopularityTier.Obscure, tier));
    }

    [Fact]
    public async Task A_timeout_is_a_warning_and_a_cancelled_run_stops()
    {
        var logger = new WarningLogger();
        await CatalogSyncJob.TrySyncPopularityAsync(
            _ => throw new TaskCanceledException("timeout"), logger, TestContext.Current.CancellationToken);
        Assert.Equal(LogLevel.Warning, Assert.Single(logger.Levels));
        await Assert.ThrowsAsync<OperationCanceledException>(() => CatalogSyncJob.TrySyncPopularityAsync(
            _ => throw new OperationCanceledException(), logger, new CancellationToken(canceled: true)));
    }

    private sealed class WarningLogger : ILogger
    {
        public List<LogLevel> Levels { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Levels.Add(logLevel);
    }
}
