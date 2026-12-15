using TenThousandHours.Questions;
using TenThousandHours.Questions.Sources;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>The craft kinds (T49): ingredient, ingredient-count and craft-time, on a made-up Workbench and Lavatory.</summary>
public sealed class CraftQuestionTests
{
    private const long ToolPage = 50;
    private const long LeakyInputPage = 301;
    private const long LeakyProductPage = 300;
    private const long DuoPage = 310;

    private readonly List<QuizItem> _items = [];
    private readonly List<QuizCraft> _crafts = [];

    public CraftQuestionTests()
    {
        // 12 plain inputs (pages 1-12), a tool (50), 24 products (100-123).
        for (var page = 1; page <= 12; page++)
        {
            AddItem(page, $"Input {Code(page)}");
        }

        AddItem(ToolPage, "Tool xx");
        for (var index = 0; index < 24; index++)
        {
            AddItem(100 + index, $"Product {Code(index)}");
        }

        AddItem(LeakyProductPage, "Gadget Zed");
        AddItem(LeakyInputPage, "Zed");
        AddItem(DuoPage, "Duo thing");
        for (var page = 400; page <= 405; page++)
        {
            AddItem(page, $"Extra {Code(page - 400)}");
        }

        int[] counts = [1, 2, 3, 4, 5, 6, 8];
        for (var index = 0; index < 20; index++)
        {
            _crafts.Add(Craft(
                $"wb-{index:00}",
                "Workbench",
                100 + index,
                120 + index * 900,
                Row(index % 12 + 1, counts[index % counts.Length]),
                Row((index + 4) % 12 + 1, counts[(index + 3) % counts.Length]),
                index == 0 ? Row(ToolPage, 1, tool: true) : Row((index + 8) % 12 + 1, counts[(index + 5) % counts.Length])));
        }

        // A station below the minimum: no group.
        for (var index = 0; index < 14; index++)
        {
            _crafts.Add(Craft($"lav-{index:00}", "Lavatory", 100 + index, 600 + index * 600, Row(index % 12 + 1, 2)));
        }

        // The input's name is part of the product's name.
        _crafts.Add(Craft("wb-leak", "Workbench", LeakyProductPage, 100_000, Row(LeakyInputPage, 2), Row(1, 3)));
        // One product, two recipes with different inputs and counts.
        _crafts.Add(Craft("wb-duo-a", "Workbench", DuoPage, 150_000, Row(1, 2), Row(2, 3)));
        _crafts.Add(Craft("wb-duo-b", "Workbench", DuoPage, 160_000, Row(3, 2), Row(4, 5)));
    }

    private static string Code(int number) => $"{(char)('a' + number / 26)}{(char)('a' + number % 26)}";

    private void AddItem(long page, string name) =>
        _items.Add(new QuizItem(
            page, name, null, "Barter item", true, new Dictionary<string, double>(), new Dictionary<string, string>()));

    private static RecipeItem Row(long page, double count, bool tool = false) =>
        new($"feed-{page}", page, count, Tool: tool);

    private static QuizCraft Craft(
        string id,
        string station,
        long product,
        int seconds,
        params RecipeItem[] items) =>
        new(id, station.ToLowerInvariant(), station, 1, seconds, items, new RecipeItem($"feed-{product}", product, 1), [], null, [])
        {
            Usable = true
        };

    private QuestionCatalog Catalog(params QuizCraft[] extra) =>
        new(_items, []) { Crafts = [.. _crafts, .. extra] };

    private static QuestionKind Kind(QuestionCatalog catalog, string station, string kind) =>
        new CraftSource().CreateGroups(catalog).Single(group => group.Name == station).Kinds.Single(k => k.Name == kind);

    private static List<GeneratedQuizQuestion> Sweep(QuestionKind kind)
    {
        var questions = new List<GeneratedQuizQuestion>();
        for (var index = 0; index < kind.PoolSize; index++)
        {
            for (var seed = 0; seed < 8; seed++)
            {
                if (kind.Ask(index, new Random(seed * 7919 + index)) is { } question)
                {
                    questions.Add(question);
                }
            }
        }

        return questions;
    }

    private long PageOf(string name) => _items.Single(item => item.Name == name).PageId;

    private static void AssertFour(GeneratedQuizQuestion question)
    {
        Assert.Equal(4, question.Answers.Count);
        Assert.Equal(4, question.Answers.Select(answer => answer.Label).Distinct().Count());
        Assert.InRange(question.CorrectAnswerIndex, 0, 3);
    }

    [Fact]
    public void One_group_per_station_with_enough_crafts_and_four_kinds_each()
    {
        var group = new CraftSource().CreateGroups(Catalog()).Single();
        Assert.Equal("Workbench", group.Name);
        Assert.Equal(["ingredient", "ingredient-count", "craft-time", "craft-into"], group.Kinds.Select(kind => kind.Name));
        Assert.Empty(new CraftSource().CreateGroups(new QuestionCatalog([], [])));
    }

    [Fact]
    public void Quest_edition_fractional_empty_and_unusable_crafts_are_not_asked()
    {
        var plain = Catalog();
        var bad = Catalog(
            Craft("q", "Workbench", 400, 1000, Row(1, 2)) with { QuestItemIds = ["quest"] },
            Craft("e", "Workbench", 401, 1000, Row(1, 2)) with { GameEditions = ["Edge of Darkness"] },
            Craft("f", "Workbench", 402, 1000, Row(1, 0.66)),
            Craft("n", "Workbench", 403, 1000),
            Craft("u", "Workbench", 404, 1000, Row(1, 2)) with { Usable = false });
        foreach (var kind in new[] { "ingredient", "craft-time" })
        {
            Assert.Equal(Kind(plain, "Workbench", kind).PoolSize, Kind(bad, "Workbench", kind).PoolSize);
        }
    }

    [Fact]
    public void Ingredient_has_one_right_consumed_input_and_wrong_inputs_no_recipe_of_the_product_uses()
    {
        var catalog = Catalog();
        var questions = Sweep(Kind(catalog, "Workbench", "ingredient"));
        Assert.True(questions.Count > 20);
        foreach (var question in questions)
        {
            AssertFour(question);
            Assert.Matches(@"^Which of these do you need to craft this at the Workbench\?$", question.Question);
            var productPage = PageOf(question.ItemName!);
            var recipes = catalog.Crafts.Where(craft => craft.Product.PageId == productPage).ToArray();
            var used = recipes.SelectMany(craft => craft.Items).Select(item => item.PageId).ToHashSet();
            var consumed = recipes.SelectMany(craft => craft.Items).Where(item => !item.Tool).Select(item => item.PageId).ToHashSet();
            for (var index = 0; index < 4; index++)
            {
                var page = question.Answers[index].ItemPageId;
                Assert.NotNull(page);
                if (index == question.CorrectAnswerIndex)
                {
                    Assert.Contains(page, consumed);
                }
                else
                {
                    Assert.DoesNotContain(page, used);
                }
            }
        }
    }

    [Fact]
    public void Tools_are_never_the_right_answer_or_a_wrong_answer_of_their_own_product()
    {
        var questions = Sweep(Kind(Catalog(), "Workbench", "ingredient"));
        var first = questions.Where(question => question.ItemName == "Product aa").ToList();
        Assert.NotEmpty(first);
        Assert.All(first, question =>
        {
            Assert.NotEqual(ToolPage, question.Answers[question.CorrectAnswerIndex].ItemPageId);
            Assert.DoesNotContain(question.Answers, answer => answer.ItemPageId == ToolPage);
        });
    }

    [Fact]
    public void A_product_with_two_recipes_never_shows_the_other_recipes_inputs_as_wrong_answers()
    {
        var questions = Sweep(Kind(Catalog(), "Workbench", "ingredient")).Where(question => question.ItemName == "Duo thing").ToList();
        Assert.NotEmpty(questions);
        Assert.All(questions, question =>
        {
            Assert.All(
                question.Answers.Where((_, index) => index != question.CorrectAnswerIndex),
                answer => Assert.DoesNotContain(answer.ItemPageId!.Value, new long[] { 1, 2, 3, 4 }));
            Assert.Contains(question.Answers[question.CorrectAnswerIndex].ItemPageId!.Value, new long[] { 1, 2, 3, 4 });
        });
    }

    [Fact]
    public void Leak_rule_an_input_whose_name_is_in_the_product_name_is_never_an_answer_for_it()
    {
        var questions = Sweep(Kind(Catalog(), "Workbench", "ingredient")).Where(question => question.ItemName == "Gadget Zed").ToList();
        Assert.NotEmpty(questions);
        Assert.All(questions, question =>
        {
            Assert.DoesNotContain(question.Answers, answer => answer.ItemPageId == LeakyInputPage);
            Assert.Equal(1, question.Answers[question.CorrectAnswerIndex].ItemPageId);
        });
    }

    [Fact]
    public void Ingredient_count_has_the_real_count_and_three_counts_that_exist_at_the_station()
    {
        var catalog = Catalog();
        var questions = Sweep(Kind(catalog, "Workbench", "ingredient-count"));
        Assert.True(questions.Count > 40);
        var stationCounts = catalog.Crafts.Where(craft => craft.Station == "Workbench")
            .SelectMany(craft => craft.Items).Select(item => item.Count).ToHashSet();
        foreach (var question in questions)
        {
            AssertFour(question);
            Assert.StartsWith("How many of these does it take to craft ", question.Question);
            Assert.EndsWith(" at the Workbench?", question.Question);
            Assert.NotNull(question.ItemName);
            Assert.NotNull(question.QuestionItemPageId);
            Assert.All(question.Answers, answer => Assert.Contains(double.Parse(answer.Label), stationCounts));
            var craft = catalog.Crafts.First(c => c.Station == "Workbench" && question.Question.Contains($" {catalog.Items.Single(i => i.PageId == c.Product.PageId).Name} at"));
            var input = craft.Items.Single(item => item.PageId == question.QuestionItemPageId);
            Assert.False(input.Tool);
            Assert.Equal(input.Count.ToString("0"), question.Answers[question.CorrectAnswerIndex].Label);
        }
    }

    [Fact]
    public void Ingredient_count_names_the_amount_made_and_skips_tools_and_products_with_differing_recipes()
    {
        var three = Craft("wb-three", "Workbench", 405, 5000, Row(5, 2), Row(6, 3)) with
        {
            Product = new RecipeItem("feed-405", 405, 3)
        };
        var catalog = Catalog(three);
        var questions = Sweep(Kind(catalog, "Workbench", "ingredient-count"));
        Assert.Contains(questions, question => question.Question.Contains("craft 3x Extra af at the"));
        Assert.DoesNotContain(questions, question => question.QuestionItemPageId == ToolPage);
        Assert.DoesNotContain(questions, question => question.Question.Contains("Duo thing"));
    }

    [Fact]
    public void Craft_time_asks_longest_or_shortest_with_one_recipe_products_and_the_duration_at_the_reveal()
    {
        var catalog = Catalog();
        var questions = Sweep(Kind(catalog, "Workbench", "craft-time"));
        Assert.True(questions.Count > 20);
        Assert.Contains(questions, question => question.Question.EndsWith("takes the longest?"));
        Assert.Contains(questions, question => question.Question.EndsWith("takes the shortest?"));
        foreach (var question in questions)
        {
            AssertFour(question);
            Assert.True(question.IsComparison);
            Assert.Matches(@"^Which of these Workbench crafts takes the (longest|shortest)\?$", question.Question);
            Assert.DoesNotContain(question.Answers, answer => answer.Label == "Duo thing");
            var seconds = question.Answers
                .Select(answer => catalog.Crafts.Single(craft => catalog.Items.Single(i => i.PageId == craft.Product.PageId).Name == answer.Label
                    && craft.Station == "Workbench").DurationSeconds)
                .ToArray();
            var expected = question.Question.EndsWith("longest?") ? seconds.Max() : seconds.Min();
            Assert.Equal(expected, seconds[question.CorrectAnswerIndex]);
            Assert.All(question.Answers, answer => Assert.NotNull(answer.RevealDetail));
            var sorted = seconds.Order().ToArray();
            for (var index = 1; index < 4; index++)
            {
                Assert.True(sorted[index] - sorted[index - 1] >= 0.05 * sorted[index], "durations must be 5% apart");
            }
        }
    }

    [Fact]
    public void Craft_time_never_pairs_products_with_nearly_equal_durations()
    {
        // 1000 s and 1030 s are 3% apart: with only these four products no question can be made.
        var items = new List<QuizItem>(_items);
        var crafts = Enumerable.Range(0, 15)
            .Select(index => Craft($"t-{index}", "Workbench", 100 + index, 1000 + index * 10, Row(1, 2)))
            .ToArray();
        var catalog = new QuestionCatalog(items, []) { Crafts = crafts };
        Assert.Empty(Sweep(Kind(catalog, "Workbench", "craft-time")));
    }

    [Theory]
    [InlineData(6240, "1 h 44 min")]
    [InlineData(2700, "45 min")]
    [InlineData(7200, "2 h")]
    [InlineData(90, "1 min 30 s")]
    [InlineData(60, "1 min")]
    public void Durations_are_shown_as_hours_and_minutes(int seconds, string expected) =>
        Assert.Equal(expected, CraftSource.FormatDuration(seconds));
}
