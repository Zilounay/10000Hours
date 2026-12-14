using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TenThousandHours.Data;
using TenThousandHours.Questions;
using TenThousandHours.Questions.Sources;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>The wiki text in its three formats, and the feed value that wins over it (T22).</summary>
public sealed class SlotCapacityTests
{
    private static double? Wiki(string key, string text) =>
        SlotCapacity.FromWiki(new Dictionary<string, string> { [key] = text }, new Dictionary<string, double>());

    [Theory]
    [InlineData("4x5 grid (20 slots)", 20)]
    [InlineData("5x6 (30 slots)", 30)]
    [InlineData("1x1 grid (1 slot)", 1)]
    [InlineData("4x2 + 1x2 grid (10 slots)", 10)]
    [InlineData("35 slots 1x 5x5 grid 2x 1x2 grid 1x 3x2 grid", 35)]
    [InlineData("20 Slots", 20)]
    public void The_slots_field_of_the_wiki_is_read_in_all_its_formats(string text, double expected) =>
        Assert.Equal(expected, Wiki("slots", text));

    [Fact]
    public void A_case_says_it_in_its_effect() =>
        Assert.Equal(64, Wiki("effect", "Provides 64 inventory slots while only taking up 16"));

    [Fact]
    public void The_cells_it_takes_in_the_stash_are_never_the_capacity()
    {
        Assert.Null(Wiki("effect", "Reduces your speed"));
        Assert.Null(SlotCapacity.FromWiki(
            new Dictionary<string, string> { ["grid"] = "4x4" }, new Dictionary<string, double>()));
    }

    [Fact]
    public void A_number_without_text_is_the_count()
    {
        Assert.Equal(
            6,
            SlotCapacity.FromWiki(new Dictionary<string, string>(), new Dictionary<string, double> { ["slots"] = 6 }));
    }

    [Fact]
    public void The_feed_value_wins_over_the_wiki()
    {
        var texts = new Dictionary<string, string> { ["slots"] = "4x5 grid (20 slots)" };
        var item = new QuizItem(
            1, "Pack", null, ItemTypes.Backpack, false,
            new Dictionary<string, double> { [SlotCapacity.FeedStatKey] = 24 }, texts);
        Assert.Equal(24, SlotCapacity.Read(item));
        Assert.Equal(20, SlotCapacity.Read(item with { Numbers = new Dictionary<string, double>() }));
    }
}

public sealed class ItemVariantTests
{
    [Theory]
    [InlineData("Camelbak Tri-Zip assault backpack (Foliage)", "Camelbak Tri-Zip assault backpack")]
    [InlineData("Camelbak Tri-Zip assault backpack (MultiCam)", "Camelbak Tri-Zip assault backpack")]
    [InlineData("Mystery Ranch Terraframe backpack (Christmas Edition)", "Mystery Ranch Terraframe backpack")]
    [InlineData("Secure container Gamma (Loui Peeton)", "Secure container Gamma")]
    [InlineData("Scav backpack", "Scav backpack")]
    // Not a colour: part of what the item is.
    [InlineData("M855 (Reduced delay)", "M855 (Reduced delay)")]
    [InlineData("6B13 assault armor (Infantry)", "6B13 assault armor (Infantry)")]
    [InlineData("Plate carrier (Level III)", "Plate carrier (Level III)")]
    [InlineData("Water bottle (400ml)", "Water bottle (400ml)")]
    [InlineData("5.56x45 ammo pack (50 pcs)", "5.56x45 ammo pack (50 pcs)")]
    [InlineData("Some bag (Front)", "Some bag (Front)")]
    [InlineData("  Extra   spaces  (Black) ", "Extra spaces")]
    public void The_key_is_the_name_without_a_colour_bracket(string name, string expected) =>
        Assert.Equal(expected, ItemVariants.GetVariantKey(name));

    [Fact]
    public void A_name_that_is_only_a_bracket_stays()
    {
        Assert.Equal("(Black)", ItemVariants.GetVariantKey("(Black)"));
    }
}

/// <summary>Storing feed values as stats (T22): a wiki import and a price sync leave each other's rows alone.</summary>
public sealed class FeedStatTests : IAsyncLifetime
{
    private readonly TestCatalog _catalog = new();
    private CatalogItem _pack = null!;
    private CatalogItem _rig = null!;
    private CatalogItem _magazine = null!;
    private CatalogItem _lost = null!;

    public async ValueTask InitializeAsync()
    {
        _pack = _catalog.Add("Backpack", "Pack", ("slots", "4x5 grid (20 slots)"));
        _pack.GameItemId = "pack";
        _rig = _catalog.Add("Chest rig", "Rig");
        _rig.GameItemId = "rig";
        _magazine = _catalog.Add("Magazine", "Magazine");
        _magazine.GameItemId = "mag";
        _lost = _catalog.Add("Backpack", "Lost");
        _lost.GameItemId = "lost";
        _catalog.AddFeedValue(_lost, SlotCapacity.FeedStatKey, 12);
        _catalog.AddOffer(_pack, "Ragman", playerBuys: true, 100);
        await _catalog.SaveAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => _catalog.DisposeAsync();

    private static TarkovFeedItems Feed(params (string Id, double? Capacity)[] items)
    {
        var entries = items.ToDictionary(
            item => item.Id,
            item => (object)new Dictionary<string, object?>
            {
                ["types"] = new[] { "mods" },
                ["properties"] = item.Capacity is { } capacity ? new { capacity } : new { }
            });
        var document = JsonDocument.Parse(JsonSerializer.Serialize(entries));
        return TarkovFeedItems.Parse(document.RootElement);
    }

    private async Task<int> ApplyAsync(TarkovFeedItems feed)
    {
        await using var db = _catalog.CreateDbContext();
        var matcher = FeedItemMatcher.Create(
            feed,
            await db.CatalogItems
                .Select(item => new CatalogItemRef(item.PageId, item.GameItemId, item.Name, item.IsActive))
                .ToListAsync(TestContext.Current.CancellationToken));
        return await FeedStatSync.ApplyAsync(
            db, feed, matcher, FeedStatTable.Rules, DateTimeOffset.UtcNow,
            NullLogger.Instance, TestContext.Current.CancellationToken);
    }

    private async Task<Dictionary<string, double>> FeedValuesAsync()
    {
        await using var db = _catalog.CreateDbContext();
        return await db.ItemStats
            .Where(stat => stat.ContextKey.StartsWith("feed:"))
            .Include(stat => stat.Item)
            .ToDictionaryAsync(stat => stat.Item.Name, stat => stat.NumericValue!.Value, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_capacity_is_stored_for_slot_holders_only_and_marked_as_a_feed_row()
    {
        // A magazine's capacity is its rounds, not slots.
        Assert.Equal(2, await ApplyAsync(Feed(("pack", 24), ("rig", 8), ("mag", 30))));

        Assert.Equal(new Dictionary<string, double> { ["Pack"] = 24, ["Rig"] = 8 }, await FeedValuesAsync());
        await using var db = _catalog.CreateDbContext();
        var row = await db.ItemStats.SingleAsync(
            stat => stat.ItemPageId == _pack.PageId && stat.StatCategoryKey == SlotCapacity.FeedStatKey,
            TestContext.Current.CancellationToken);
        Assert.Equal("feed:capacity_slots", row.ContextKey);
        Assert.Contains("Tarkov.dev", row.ContextJson);
    }

    [Fact]
    public async Task An_item_whose_feed_value_disappears_loses_the_stat_and_the_others_are_updated()
    {
        await ApplyAsync(Feed(("pack", 24), ("rig", 8), ("lost", 12)));
        await ApplyAsync(Feed(("pack", 26), ("lost", null)));

        Assert.Equal(new Dictionary<string, double> { ["Pack"] = 26 }, await FeedValuesAsync());
    }

    [Fact]
    public async Task A_feed_without_any_capacity_changes_nothing()
    {
        Assert.Equal(0, await ApplyAsync(Feed(("pack", null), ("rig", null))));

        // The row that was stored before stays.
        Assert.Equal(new Dictionary<string, double> { ["Lost"] = 12 }, await FeedValuesAsync());
    }

    [Fact]
    public async Task A_feed_row_has_a_context_key_so_the_wiki_import_does_not_delete_it_and_the_wiki_rows_stay()
    {
        await ApplyAsync(Feed(("pack", 24)));

        await using var db = _catalog.CreateDbContext();
        // What WikiCatalogImporter deletes: the wiki rows of an item, the ones without a context key.
        await db.ItemStats
            .Where(stat => stat.ItemPageId == _pack.PageId && stat.ContextKey == string.Empty)
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(24, (await FeedValuesAsync())["Pack"]);
        await ApplyAsync(Feed(("pack", 25)));
        Assert.Equal(
            [_pack.PageId],
            await db.ItemStats
                .Where(stat => stat.ContextKey.StartsWith("trader:"))
                .Select(stat => stat.ItemPageId)
                .ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_price_sync_stores_the_feed_values_and_replaces_only_its_own_rows()
    {
        var web = new FakeWeb();
        web.FeedJson = JsonSerializer.Serialize(new
        {
            data = new
            {
                items = new Dictionary<string, object>
                {
                    ["pack"] = new
                    {
                        types = new[] { "backpack" },
                        sellToTrader = new[] { new { trader = "t1", price = 100, currency = "RUB" } },
                        properties = new { capacity = 24 }
                    }
                }
            }
        });
        var prices = new TarkovTraderPriceSyncClient(
            web, new TarkovFeedSource(web), _catalog, TestCatalog.CreateGenerator(_catalog),
            NullLogger<TarkovTraderPriceSyncClient>.Instance);

        await prices.SyncPricesAsync(CancellationToken.None);

        Assert.Equal(new Dictionary<string, double> { ["Pack"] = 24 }, await FeedValuesAsync());
        await using var db = _catalog.CreateDbContext();
        // The wiki row of the same stat family is untouched.
        Assert.Equal(
            "4x5 grid (20 slots)",
            (await db.ItemStats.SingleAsync(
                stat => stat.ItemPageId == _pack.PageId && stat.StatCategoryKey == "slots",
                TestContext.Current.CancellationToken)).TextValue);

        // A failed feed changes nothing.
        // (A new feed source: the old one remembers the download that worked.)
        web.FeedFails = true;
        var failing = new TarkovTraderPriceSyncClient(
            web, new TarkovFeedSource(web), _catalog, TestCatalog.CreateGenerator(_catalog),
            NullLogger<TarkovTraderPriceSyncClient>.Instance);
        await Assert.ThrowsAnyAsync<Exception>(() => failing.SyncPricesAsync(CancellationToken.None));
        Assert.Equal(new Dictionary<string, double> { ["Pack"] = 24 }, await FeedValuesAsync());
    }
}

/// <summary>What the slot questions ask and never ask (T22), over 24 hours.</summary>
public sealed class SlotQuestionTests : IAsyncLifetime
{
    private const long FirstRound = 496_000L * RoundExporter.RoundsPerHour;
    private const int Rounds = 24 * RoundExporter.RoundsPerHour;

    private readonly TestCatalog _catalog = new();
    private QuestionCatalog _questions = null!;
    private IReadOnlyList<GeneratedQuizQuestion> _generated = [];

    // "AA", "AB": a name without digits, which would be taken for a value.
    private static string Name(string type, int index) => $"{type} {(char)('A' + index / 26)}{(char)('A' + index % 26)}";

    public async ValueTask InitializeAsync()
    {
        foreach (var type in new[] { "Backpack", "Chest rig", "Armored chest rig", "Container" })
        {
            for (var i = 0; i < 20; i++)
            {
                var item = _catalog.Add(type, Name(type, i), ("slots", $"4x5 grid ({4 + i * 3} slots)"));
                if (i == 3)
                {
                    // The feed says something else than the wiki: the feed wins.
                    _catalog.AddFeedValue(item, SlotCapacity.FeedStatKey, 4 + i * 3 + 1);
                }

                if (i % 5 == 0)
                {
                    // Two colour variants of the same item: the same slots, the same base name.
                    foreach (var colour in new[] { "Black", "MultiCam" })
                    {
                        _catalog.Add(type, $"{Name(type, i)} ({colour})", ("slots", $"4x5 grid ({4 + i * 3} slots)"));
                    }
                }
            }
        }

        // Variants with other pouches have other slots: two items, but never in one question.
        foreach (var family in new[] { "ZA", "ZB", "ZC", "ZD" })
        {
            _catalog.Add("Backpack", $"Backpack {family} (Black)", ("slots", "5x6 grid (51 slots)"));
            _catalog.Add("Backpack", $"Backpack {family} (Red)", ("slots", "5x6 grid (53 slots)"));
        }

        // A name that shows the number (30 slots) and a short name on the tile that does.
        _catalog.Add("Backpack", "Backpack Thirty 30", ("slots", "5x6 grid (30 slots)"));
        _catalog.Add("Backpack", "Backpack Tiled", ("slots", "5x6 grid (31 slots)")).ShortName = "T31";
        _catalog.Add("Backpack", "Backpack Tiled again", ("slots", "5x6 grid (32 slots)")).FeedShortName = "TG32";

        // Too few different items for turns of their own.
        for (var i = 0; i < 8; i++)
        {
            _catalog.Add("Secure container", Name("Secure container", i), ("slots", $"3x3 grid ({4 + i} slots)"));
        }

        await _catalog.SaveAsync(TestContext.Current.CancellationToken);
        _questions = await QuestionCatalog.LoadAsync(_catalog);

        var weights = TestCatalog.PlanWeights.ToDictionary(pair => pair.Key, _ => 0);
        weights["slots"] = 1;
        var generator = TestCatalog.CreateGenerator(_catalog, weights);
        var generated = new List<GeneratedQuizQuestion>();
        for (var index = 0; index < Rounds; index++)
        {
            if (await generator.GenerateAsync(
                    RoundExporter.GameSlug, FirstRound + index, TestContext.Current.CancellationToken) is { } question)
            {
                generated.Add(question);
            }
        }

        _generated = generated;
    }

    public ValueTask DisposeAsync() => _catalog.DisposeAsync();

    private static string TypeOf(string itemName) => itemName[..itemName.LastIndexOf(' ')];

    private IEnumerable<GeneratedQuizQuestion> Comparisons => _generated.Where(question => question.IsComparison);

    [Fact]
    public void The_wording_names_the_group_and_not_the_item()
    {
        Assert.Equal(Rounds, _generated.Count);
        Assert.All(_generated, question => Assert.Equal("slots", question.Category));
        foreach (var noun in new[] { "backpack", "chest rig", "armored chest rig", "container" })
        {
            Assert.Contains(_generated, question => question.Question == $"How many slots does this {noun} have?");
            Assert.Contains(_generated, question => question.Question == $"Which {noun} has the most slots?");
            Assert.Contains(_generated, question => question.Question == $"Which {noun} has the fewest slots?");
        }

        Assert.All(
            _generated.Where(question => !question.IsComparison),
            question => Assert.NotNull(question.ItemName));
    }

    [Fact]
    public void The_five_groups_are_never_mixed()
    {
        Assert.NotEmpty(Comparisons);
        foreach (var question in Comparisons)
        {
            Assert.Single(question.Answers.Select(answer => TypeOf(answer.Label.Split(" (")[0])).Distinct());
        }
    }

    [Fact]
    public void The_few_secure_containers_take_a_quarter_of_the_cases_turns()
    {
        var pools = SlotsSource.PoolSizes(_questions);
        Assert.True(pools["secure containers"] < SlotsSource.MinGroupPool);
        Assert.True(pools["backpacks"] >= SlotsSource.MinGroupPool);
        var secure = _generated.Count(question => question.Question.Contains("secure container"));
        var cases = _generated.Count(question => question.Question.Contains("container")) - secure;
        Assert.InRange(secure, 1, cases / 2);
        Assert.Equal(4, SlotsSource.PoolSizes(_questions).Count(pair => pair.Value >= SlotsSource.MinGroupPool));
    }

    [Fact]
    public void Colour_variants_are_one_item_and_never_two_in_one_question()
    {
        foreach (var question in Comparisons)
        {
            var keys = question.Answers.Select(answer => ItemVariants.GetVariantKey(answer.Label)).ToArray();
            Assert.Equal(keys.Length, keys.Distinct().Count());
        }

        // The variants of an item merge into one: 20 items, not 20 plus 8 variants; the 4 families with two values are 8 items.
        Assert.Equal(28, SlotsSource.PoolSizes(_questions)["backpacks"]);
        Assert.Contains(Comparisons, question => question.Answers.Any(answer => answer.Label.StartsWith("Backpack Z")));
    }

    [Fact]
    public void The_feed_value_is_the_right_answer_and_not_the_wiki_text()
    {
        // Item 3 has 13 slots in the wiki and 14 in the feed.
        var asked = _generated.Where(question => question.ItemName == "Backpack AD").ToArray();
        Assert.NotEmpty(asked);
        foreach (var question in asked)
        {
            Assert.Equal("14", question.Answers[question.CorrectAnswerIndex].Label);
            Assert.DoesNotContain(question.Answers, answer => answer.Label == "13");
        }

        foreach (var question in Comparisons)
        {
            foreach (var answer in question.Answers.Where(answer => answer.Label.StartsWith("Backpack AD")))
            {
                Assert.Equal("Slots: 14", answer.RevealDetail);
            }
        }
    }

    [Fact]
    public void An_item_whose_name_or_tile_shows_the_number_is_never_asked_about()
    {
        foreach (var name in new[] { "Backpack Thirty 30", "Backpack Tiled", "Backpack Tiled again" })
        {
            Assert.DoesNotContain(_generated, question =>
                question.ItemName == name || question.Answers.Any(answer => answer.Label == name));
        }
    }

    [Fact]
    public void The_wrong_slot_counts_are_counts_of_the_same_group_near_the_right_one()
    {
        var valuesByNoun = new[] { ("backpack", "Backpack"), ("chest rig", "Chest rig") }
            .ToDictionary(
                pair => pair.Item1,
                pair => _questions.Items.Where(item => item.Type == pair.Item2).Select(SlotCapacity.Read).ToHashSet());
        var asked = _generated.Where(question => !question.IsComparison && question.Question.Contains("backpack")).ToArray();
        Assert.NotEmpty(asked);
        foreach (var question in asked)
        {
            var values = question.Answers.Select(answer => double.Parse(answer.Label)).ToArray();
            Assert.Equal(4, values.Distinct().Count());
            Assert.All(values, value => Assert.Contains(value, valuesByNoun["backpack"]));
        }
    }
}
