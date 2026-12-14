using TenThousandHours.Data;
using TenThousandHours.Questions;
using TenThousandHours.Questions.Sources;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>What a trader pays you (T24): the best trader of an item, in roubles, and the questions built on it.</summary>
public sealed class BestBuyerTests : IAsyncLifetime
{
    private const long FirstRound = 496_000L * RoundExporter.RoundsPerHour;
    private const int Rounds = 24 * RoundExporter.RoundsPerHour;
    private const int PerType = 40;

    // The game's own rate is about 123 and varies per offer; the test uses 120 so that nothing can pass by luck.
    private const double Rate = 120;

    private readonly TestCatalog _catalog = new();
    private QuestionCatalog _questions = null!;
    private IReadOnlyList<GeneratedQuizQuestion> _generated = [];

    public async ValueTask InitializeAsync()
    {
        for (var i = 0; i < PerType; i++)
        {
            // Mechanic pays most; Prapor and Ref offer far more but are never the best buyer.
            var parts = _catalog.Add("Stock", $"Stock {i}");
            _catalog.AddOffer(parts, "Mechanic", playerBuys: false, 10_000 + i * 100);
            _catalog.AddOffer(parts, "Prapor", playerBuys: false, 90_000);
            _catalog.AddOffer(parts, "Ref", playerBuys: false, 900_000);
            _catalog.AddOffer(parts, "Skier", playerBuys: false, 80_000);
            _catalog.AddOffer(parts, "Fence", playerBuys: false, 70_000);

            // Therapist beats Mechanic.
            var medicine = _catalog.Add("Medical item", $"Medicine {i}");
            _catalog.AddOffer(medicine, "Therapist", playerBuys: false, 7_000 + i * 90);
            _catalog.AddOffer(medicine, "Mechanic", playerBuys: false, 2_000 + i * 10);

            // Peacekeeper pays dollars: 100 dollars is 12,000 roubles, more than Jaeger's 11,000.
            var ammo = _catalog.Add("Ammo", $"Round {i}");
            _catalog.AddOffer(ammo, "Peacekeeper", playerBuys: false, 100 + i, "USD", (100 + i) * Rate);
            _catalog.AddOffer(ammo, "Jaeger", playerBuys: false, 11_000 + i * 50);

            // 160 dollars is 19,200 roubles, less than Jaeger's 30,000: the raw 160 must not win.
            var clothes = _catalog.Add("Headwear", $"Hat {i}");
            _catalog.AddOffer(clothes, "Peacekeeper", playerBuys: false, 160 + i, "USD", (160 + i) * Rate);
            _catalog.AddOffer(clothes, "Jaeger", playerBuys: false, 30_000 + i * 50);

            // Ragman is the only trader of these.
            var cloth = _catalog.Add("Backpack", $"Pack {i}");
            _catalog.AddOffer(cloth, "Ragman", playerBuys: false, 1_000 + i * 17);
        }

        // Peacekeeper is the best buyer of six items only: too small a pool for a group of its own.
        for (var i = 0; i < 6; i++)
        {
            var rare = _catalog.Add("Electronics", $"Rarity {i}");
            _catalog.AddOffer(rare, "Peacekeeper", playerBuys: false, 300 + i, "USD", (300 + i) * Rate);
            _catalog.AddOffer(rare, "Mechanic", playerBuys: false, 1_000);
        }

        _tie = _catalog.Add("Stock", "Tie");
        _catalog.AddOffer(_tie, "Mechanic", playerBuys: false, 12_000);
        _catalog.AddOffer(_tie, "Peacekeeper", playerBuys: false, 100, "USD", 12_000);

        _unrated = _catalog.Add("Stock", "Unrated");
        _catalog.AddOffer(_unrated, "Mechanic", playerBuys: false, 5_000);
        _catalog.AddOffer(_unrated, "Peacekeeper", playerBuys: false, 500, "USD");

        _onlyExcluded = _catalog.Add("Stock", "Only excluded");
        _catalog.AddOffer(_onlyExcluded, "Prapor", playerBuys: false, 9_000);
        _catalog.AddOffer(_onlyExcluded, "Fence", playerBuys: false, 9_500);

        _catalog.AddOffer(_catalog.Add("Stock", "Sold to Mechanic"), "Mechanic", playerBuys: true, 40_000);

        await _catalog.SaveAsync(TestContext.Current.CancellationToken);
        _questions = await QuestionCatalog.LoadAsync(_catalog);

        var weights = TestCatalog.PlanWeights.ToDictionary(pair => pair.Key, _ => 0);
        weights["trader-buys"] = 1;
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

    private CatalogItem _tie = null!;
    private CatalogItem _unrated = null!;
    private CatalogItem _onlyExcluded = null!;

    public async ValueTask DisposeAsync() => await _catalog.DisposeAsync();

    private Dictionary<string, TraderOffer> Best() =>
        TraderSource.BestBuyers(_questions.Offers).ToDictionary(offer => offer.Item.Name);

    [Fact]
    public void The_offer_in_roubles_is_loaded_with_the_price_and_a_rouble_offer_is_its_own_value()
    {
        var offers = _questions.Offers.Where(offer => !offer.PlayerBuys).ToArray();
        var dollars = offers.Single(offer => offer.Item.Name == "Round 3" && offer.Trader == "Peacekeeper");
        Assert.Equal("USD", dollars.Currency);
        Assert.Equal(103, dollars.Price);
        Assert.Equal(103 * Rate, dollars.Roubles);

        var roubles = offers.Single(offer => offer.Item.Name == "Round 3" && offer.Trader == "Jaeger");
        Assert.Equal(roubles.Price, roubles.Roubles);
    }

    [Fact]
    public void A_foreign_offer_stored_before_the_rouble_value_has_none()
    {
        var old = _questions.Offers.Single(offer => offer.Item.Name == "Unrated" && offer.Trader == "Peacekeeper");
        Assert.Null(old.Roubles);
    }

    [Fact]
    public void The_best_trader_has_the_highest_offer_in_roubles()
    {
        var best = Best();
        Assert.Equal("Mechanic", best["Stock 7"].Trader);
        Assert.Equal("Therapist", best["Medicine 7"].Trader);
        Assert.Equal("Peacekeeper", best["Round 7"].Trader);
        // 167 dollars is not more than 30,350 roubles, whatever the number says.
        Assert.Equal("Jaeger", best["Hat 7"].Trader);
        Assert.Equal("Ragman", best["Pack 7"].Trader);
    }

    [Fact]
    public void The_price_stays_in_the_currency_the_trader_pays()
    {
        var offer = Best()["Round 7"];
        Assert.Equal("USD", offer.Currency);
        Assert.Equal(107, offer.Price);
    }

    [Theory]
    [InlineData("Ref")]
    [InlineData("Fence")]
    [InlineData("Prapor")]
    [InlineData("Skier")]
    public void An_excluded_trader_is_never_the_best_buyer(string trader)
    {
        Assert.DoesNotContain(TraderSource.BestBuyers(_questions.Offers), offer => offer.Trader == trader);
        Assert.DoesNotContain(_generated, question => question.Question.Contains(trader));
    }

    [Fact]
    public void An_item_only_the_excluded_traders_buy_is_left_out()
    {
        Assert.DoesNotContain("Only excluded", Best().Keys);
    }

    [Fact]
    public void A_tie_between_two_traders_leaves_the_item_out()
    {
        Assert.DoesNotContain("Tie", Best().Keys);
        Assert.DoesNotContain(_generated, question =>
            question.ItemName == "Tie" || question.Answers.Any(answer => answer.Label == "Tie"));
    }

    [Fact]
    public void A_tie_of_one_trader_with_himself_is_not_a_tie()
    {
        var item = new QuizItem(1, "Same", null, "Stock", false, new Dictionary<string, double>(), new Dictionary<string, string>());
        var best = TraderSource.BestBuyers(
        [
            new TraderOffer(item, "Mechanic", false, 100, "RUB", 100),
            new TraderOffer(item, "Mechanic", false, 100, "RUB", 100)
        ]).ToArray();
        Assert.Single(best);
    }

    [Fact]
    public void A_foreign_offer_without_a_rouble_value_is_not_guessed()
    {
        // Mechanic's 5,000 roubles would win if the missing dollar offer were ignored, and 500 dollars is more.
        Assert.DoesNotContain("Unrated", Best().Keys);
        Assert.DoesNotContain(_generated, question =>
            question.ItemName == "Unrated" || question.Answers.Any(answer => answer.Label == "Unrated"));
    }

    [Fact]
    public void What_the_player_pays_a_trader_is_not_part_of_it()
    {
        Assert.DoesNotContain("Sold to Mechanic", Best().Keys);
    }

    [Fact]
    public void A_trader_with_a_tiny_pool_gets_no_questions()
    {
        var pools = TraderSource.BestBuyers(_questions.Offers).GroupBy(offer => offer.Trader)
            .ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(6, pools["Peacekeeper"] - PerType * 1);
        var groups = new TraderSource("trader-buys", playerBuys: false).CreateGroups(_questions);
        Assert.Contains(groups, group => group.Name == "Peacekeeper");

        // Without the 40 dollar-paid rounds Peacekeeper would have 6 items: no group.
        var small = _questions.Offers.Where(offer => offer.Item.Name.StartsWith("Rarity", StringComparison.Ordinal)
            || (offer.Item.Name.StartsWith("Stock", StringComparison.Ordinal) && offer.Trader == "Mechanic")).ToArray();
        var smallGroups = new TraderSource("trader-buys", playerBuys: false)
            .CreateGroups(_questions with { Offers = small });
        Assert.DoesNotContain(smallGroups, group => group.Name == "Peacekeeper");
        Assert.Contains(smallGroups, group => group.Name == "Mechanic");
    }

    [Fact]
    public void Every_trader_buys_question_names_the_best_trader_of_every_item_it_shows()
    {
        var best = Best();
        var items = _questions.Items.ToDictionary(item => item.Name);
        var checkedComparisons = 0;
        var checkedValues = 0;
        foreach (var question in _generated)
        {
            if (question.IsComparison)
            {
                var shown = question.Answers.Select(answer => best[answer.Label]).ToArray();
                Assert.Equal(4, shown.Length);
                Assert.All(shown, offer => Assert.Contains($" {offer.Trader}?", question.Question));
                Assert.Single(shown.Select(offer => offer.Item.Type).Distinct());
                Assert.Single(shown.Select(offer => offer.Currency).Distinct());
                var prices = shown.Select(offer => offer.Price).ToArray();
                var right = question.CorrectAnswerIndex;
                Assert.Equal(
                    question.Question.Contains("most expensive") ? prices.Max() : prices.Min(),
                    prices[right]);
                checkedComparisons++;
            }
            else
            {
                var offer = best[question.ItemName!];
                Assert.Contains($" {offer.Trader} for?", question.Question);
                Assert.Contains(
                    offer.Currency == "USD" ? "$" : "₽",
                    question.Answers[question.CorrectAnswerIndex].Label);
                Assert.Equal(offer.Item.Name, items[question.ItemName!].Name);
                checkedValues++;
            }
        }

        Assert.True(checkedComparisons > 30, $"only {checkedComparisons} comparisons");
        Assert.True(checkedValues > 30, $"only {checkedValues} value questions");
    }

    [Fact]
    public void The_traders_take_equal_turns()
    {
        var counts = _generated
            .Select(question => question.Question)
            .Select(text => new[] { "Mechanic", "Therapist", "Jaeger", "Ragman", "Peacekeeper" }
                .Single(trader => text.Contains(trader)))
            .GroupBy(trader => trader)
            .ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(5, counts.Count);
        Assert.InRange(counts.Values.Max() - counts.Values.Min(), 0, 2);
    }
}
