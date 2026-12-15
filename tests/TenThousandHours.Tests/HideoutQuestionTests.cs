using TenThousandHours.Questions;
using TenThousandHours.Questions.Sources;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>The hideout kinds (T47), on a made-up hideout that every kind is swept completely.</summary>
public sealed class HideoutQuestionTests
{
    private static readonly string[] Names =
        ["Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel", "India", "Juliet", "Kilo", "Lima"];

    private static readonly int[] Counts = [1, 2, 3, 4, 5, 6, 8, 10, 12, 15, 20, 25];

    private readonly List<QuizItem> _items = [];
    private readonly List<QuizHideoutLevel> _levels = [];

    public HideoutQuestionTests()
    {
        foreach (var name in Names)
        {
            _items.Add(new QuizItem(
                _items.Count + 1, $"{name} widget", null, "Barter item", true,
                new Dictionary<string, double>(), new Dictionary<string, string>()));
        }

        // Every item at several levels with different counts.
        for (var station = 0; station < 4; station++)
        {
            for (var level = 1; level <= 3; level++)
            {
                var rows = Enumerable.Range(0, 5)
                    .Select(index => new RecipeItem(
                        $"feed-{(station + level + index) % Names.Length}",
                        _items[(station * 3 + level + index) % Names.Length].PageId,
                        Counts[(station * 5 + level * 3 + index) % Counts.Length]))
                    .ToArray();
                _levels.Add(Level($"s{station}", $"Station {station}", level, rows));
            }
        }
    }

    private static QuizHideoutLevel Level(
        string id,
        string station,
        int level,
        RecipeItem[]? items = null,
        MoneyAmount[]? money = null,
        TraderRequirement[]? traders = null,
        SkillRequirement[]? skills = null,
        bool usable = true) =>
        new(id, station, station.ToLowerInvariant(), level, items ?? [], money ?? [], [], traders ?? [], skills ?? [])
        {
            Usable = usable
        };

    private QuestionCatalog Catalog(IEnumerable<QuizHideoutLevel>? extra = null) =>
        new(_items, [])
        {
            HideoutLevels = [.. _levels, .. extra ?? []]
        };

    private static QuestionKind Kind(QuestionCatalog catalog, string name) =>
        new HideoutSource().CreateGroups(catalog).Single().Kinds.Single(kind => kind.Name == name);

    private static List<GeneratedQuizQuestion> Sweep(QuestionKind kind)
    {
        var questions = new List<GeneratedQuizQuestion>();
        for (var index = 0; index < kind.PoolSize; index++)
        {
            for (var seed = 0; seed < 6; seed++)
            {
                if (kind.Ask(index, new Random(seed * 7919 + index)) is { } question)
                {
                    questions.Add(question);
                }
            }
        }

        return questions;
    }

    private static void AssertFour(GeneratedQuizQuestion question)
    {
        Assert.Equal(4, question.Answers.Count);
        Assert.Equal(4, question.Answers.Select(answer => answer.Label).Distinct().Count());
        Assert.InRange(question.CorrectAnswerIndex, 0, 3);
    }

    [Fact]
    public void Source_has_one_group_with_three_kinds_and_is_empty_without_levels()
    {
        var group = new HideoutSource().CreateGroups(Catalog()).Single();
        Assert.Equal(["build-count", "build-money", "build-requirement"], group.Kinds.Select(kind => kind.Name));
        Assert.All(new HideoutSource().CreateGroups(new QuestionCatalog([], [])).Single().Kinds, kind => Assert.Equal(0, kind.PoolSize));
    }

    [Fact]
    public void Kinds_are_asked_in_the_ratio_4_1_1_over_one_cycle_of_hideout_turns()
    {
        var money = Enumerable.Range(0, 7).Select(index => Level($"m{index}", $"Rich {index}", 1, money: [new MoneyAmount("RUB", 1000 * (index + 1))]));
        var catalog = new QuestionCatalog(_items, []) { HideoutLevels = [.. Catalog().HideoutLevels, .. money, .. RequirementCatalog(_items).HideoutLevels] };
        var rotation = new QuestionRotation(new HideoutSource(), catalog);
        var questions = Enumerable.Range(0, 60)
            .Select(turn => rotation.Create(turn, isFallback: false, new Random(turn), _ => true)!)
            .ToList();
        Assert.Equal(40, questions.Count(q => q.Question.StartsWith("How many of these")));
        Assert.Equal(10, questions.Count(q => q.Question.StartsWith("How many roubles")));
        Assert.Equal(10, questions.Count(q => q.Question.Contains("loyalty level") || q.Question.Contains("skill level")));
        // The schedule is a pure function of the turn.
        var again = new QuestionRotation(new HideoutSource(), catalog);
        Assert.Equal(questions.Select(q => q.Question), Enumerable.Range(0, 60).Select(turn => again.Create(turn, false, new Random(turn), _ => true)!.Question));
    }

    [Fact]
    public void Count_is_asked_about_the_item_with_the_real_count_as_the_only_right_answer()
    {
        var catalog = Catalog();
        var questions = Sweep(Kind(catalog, "build-count"));
        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            AssertFour(question);
            Assert.Matches(@"^How many of these do you need to build the Station \d level \d\?$", question.Question);
            Assert.NotNull(question.ItemName);
            Assert.NotNull(question.QuestionItemPageId);
            var level = catalog.HideoutLevels.Single(l => question.Question.Contains($"the {l.Station} level {l.Level}?"));
            var item = _items.Single(i => i.Name == question.ItemName);
            var right = level.Items.Single(row => row.PageId == item.PageId).Count;
            Assert.Equal(right.ToString(), question.Answers[question.CorrectAnswerIndex].Label);
            // Counts are real hideout counts, never made-up ones.
            Assert.All(question.Answers, answer => Assert.Contains(int.Parse(answer.Label), Counts));
        }
    }

    [Fact]
    public void Count_wrong_answers_start_with_the_counts_of_the_same_item()
    {
        var catalog = Catalog();
        var kind = Kind(catalog, "build-count");
        foreach (var question in Sweep(kind))
        {
            var item = _items.Single(i => i.Name == question.ItemName);
            var counts = catalog.HideoutLevels.SelectMany(l => l.Items).Where(row => row.PageId == item.PageId)
                .Select(row => (int)row.Count).ToHashSet();
            var shown = question.Answers.Select(answer => int.Parse(answer.Label)).ToArray();
            // The item has at least 4 different counts here, so the whole question stays inside them.
            if (counts.Count >= 4)
            {
                Assert.All(shown, count => Assert.Contains(count, counts));
            }
        }
    }

    [Fact]
    public void Count_skips_a_name_that_shows_the_number_and_an_item_twice_in_one_level()
    {
        var items = new[]
        {
            new QuizItem(100, "Bolts 10 pack", null, "Barter item", true, new Dictionary<string, double>(), new Dictionary<string, string>()),
            new QuizItem(101, "Plain thing", "Th 7", "Barter item", true, new Dictionary<string, double>(), new Dictionary<string, string>()),
            new QuizItem(102, "Doubled thing", null, "Barter item", true, new Dictionary<string, double>(), new Dictionary<string, string>())
        };
        var level = Level(
            "x", "Trap", 1,
            [
                new RecipeItem("a", 100, 10),      // the name prints 10: skipped
                new RecipeItem("a", 100, 5),       // the same item twice in one level (and 5 is fine for the name)
                new RecipeItem("b", 101, 7),       // the short name prints 7: skipped
                new RecipeItem("c", 101, 3),       // the same item twice in one level
                new RecipeItem("d", 102, 4)
            ]);
        var other = Level("y", "Other", 1, [new RecipeItem("a", 100, 1), new RecipeItem("b", 101, 2), new RecipeItem("c", 102, 6), new RecipeItem("e", 102, 8)]);
        var catalog = new QuestionCatalog([.. _items, .. items], []) { HideoutLevels = [level, other] };
        var kind = Kind(catalog, "build-count");
        var asked = Sweep(kind);
        Assert.DoesNotContain(asked, q => q.ItemName == "Bolts 10 pack" && q.Question.Contains("Trap"));
        Assert.DoesNotContain(asked, q => q.ItemName == "Plain thing" && q.Question.Contains("Trap"));
        Assert.Contains(asked, q => q.ItemName == "Doubled thing" && q.Question.Contains("Trap"));
    }

    [Fact]
    public void Levels_that_are_not_usable_are_never_asked()
    {
        var hidden = Level("h", "Hidden station", 1, [new RecipeItem("a", 1, 9)], [new MoneyAmount("RUB", 777)], usable: false);
        var catalog = Catalog([hidden]);
        foreach (var name in new[] { "build-count", "build-money" })
        {
            Assert.DoesNotContain(Sweep(Kind(catalog, name)), question => question.Question.Contains("Hidden station"));
        }
    }

    [Fact]
    public void Money_is_formatted_like_prices_in_the_right_currency_and_has_one_right_answer()
    {
        var amounts = new[] { 2000, 5000, 12500, 150000, 380000, 1000000, 8500000 };
        var rouble = amounts.Select((amount, index) => Level($"r{index}", $"Rich {index}", 1, money: [new MoneyAmount("RUB", amount)]));
        // Two euro amounts and one dollar amount are too few to make four answers: never asked.
        var euro = Level("e", "Euro station", 1, money: [new MoneyAmount("EUR", 600)]);
        var euro2 = Level("e2", "Euro station 2", 1, money: [new MoneyAmount("EUR", 900)]);
        var dollar = Level("d", "Dollar station", 1, money: [new MoneyAmount("USD", 5000)]);
        var catalog = new QuestionCatalog(_items, []) { HideoutLevels = [.. rouble, euro, euro2, dollar] };
        var kind = Kind(catalog, "build-money");
        Assert.Equal(7, kind.PoolSize);
        var questions = Sweep(kind);
        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            AssertFour(question);
            Assert.Null(question.ItemName);
            Assert.Matches(@"^How many roubles does it cost to build the Rich \d level 1\?$", question.Question);
            Assert.All(question.Answers, answer => Assert.Matches(@"^\d{1,3}(,\d{3})* ₽$", answer.Label));
            var index = int.Parse(question.Question.Split("Rich ")[1][..1]);
            Assert.Equal(amounts[index].ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " ₽", question.Answers[question.CorrectAnswerIndex].Label);
        }

        Assert.Contains(questions, q => q.Answers.Any(a => a.Label == "8,500,000 ₽"));
    }

    [Fact]
    public void Money_in_euros_and_dollars_is_formatted_with_the_sign_when_there_are_enough_amounts()
    {
        var dollars = new[] { 100, 200, 300, 400, 500 }.Select((amount, index) => Level($"d{index}", $"Buck {index}", 1, money: [new MoneyAmount("USD", amount)]));
        var euros = new[] { 100, 200, 300, 400, 500 }.Select((amount, index) => Level($"e{index}", $"Euro {index}", 1, money: [new MoneyAmount("EUR", amount)]));
        var catalog = new QuestionCatalog(_items, []) { HideoutLevels = [.. dollars, .. euros] };
        var questions = Sweep(Kind(catalog, "build-money"));
        Assert.Contains(questions, q => q.Question.StartsWith("How many dollars") && q.Answers.All(a => a.Label.StartsWith('$')));
        Assert.Contains(questions, q => q.Question.StartsWith("How many euros") && q.Answers.All(a => a.Label.StartsWith('€')));
    }

    private static QuestionCatalog RequirementCatalog(IEnumerable<QuizItem> items)
    {
        QuizHideoutLevel[] levels =
        [
            Level("gear", "Gear Rack", 2, traders: [new TraderRequirement("t1", "Ragman", 3)]),
            Level("gear", "Gear Rack", 3, traders: [new TraderRequirement("t1", "Ragman", 4)]),
            Level("weapon", "Weapon Rack", 1, traders: [new TraderRequirement("t2", "Mechanic", 2)]),
            Level("heat", "Heating", 3, traders: [new TraderRequirement("t1", "Ragman", 2)]),
            Level("med", "Medstation", 3, skills: [new SkillRequirement("Vitality", "Vitality", 3)]),
            Level("med", "Medstation", 2, skills: [new SkillRequirement("Health", "Health", 2)]),
            Level("nutri", "Nutrition Unit", 3, skills: [new SkillRequirement("Metabolism", "Metabolism", 3)]),
            Level("lib", "Library", 1, skills: [new SkillRequirement("HideoutManagement", "Hideout Management", 5)])
        ];
        return new QuestionCatalog([.. items], []) { HideoutLevels = levels };
    }

    [Fact]
    public void Requirement_is_one_kind_for_traders_and_skills_with_one_right_answer()
    {
        var catalog = RequirementCatalog(_items);
        var kind = Kind(catalog, "build-requirement");
        Assert.Equal(8, kind.PoolSize);
        var questions = Sweep(kind);
        Assert.Equal(8 * 6, questions.Count);
        foreach (var question in questions)
        {
            AssertFour(question);
            Assert.Null(question.ItemName);
        }

        var ragman = questions.Where(q => q.Question.Contains("Gear Rack level 2")).ToArray();
        Assert.All(ragman, question =>
        {
            Assert.Equal("What trader loyalty level do you need to build the Gear Rack level 2?", question.Question);
            Assert.Equal("Ragman loyalty level 3", question.Answers[question.CorrectAnswerIndex].Label);
            // Only one answer is Ragman's real level 3 here; Ragman LL4 etc. are wrong at this rack level.
            Assert.Equal(1, question.Answers.Count(a => a.Label == "Ragman loyalty level 3"));
        });
        // Traders and levels are mixed: the same trader at other levels and other traders at the same level.
        var labels = ragman.SelectMany(q => q.Answers.Select(a => a.Label)).Distinct().ToArray();
        Assert.Contains("Ragman loyalty level 2", labels);
        Assert.Contains("Ragman loyalty level 4", labels);
        Assert.Contains("Mechanic loyalty level 3", labels);
    }

    [Fact]
    public void Skill_requirement_offers_the_same_skill_at_other_levels_and_other_hideout_skills()
    {
        var questions = Sweep(Kind(RequirementCatalog(_items), "build-requirement"))
            .Where(q => q.Question == "What skill level do you need to build the Medstation level 3?").ToArray();
        Assert.NotEmpty(questions);
        Assert.All(questions, question =>
        {
            Assert.Equal("Vitality level 3", question.Answers[question.CorrectAnswerIndex].Label);
            Assert.Equal(1, question.Answers.Count(a => a.Label == "Vitality level 3"));
        });
        var labels = questions.SelectMany(q => q.Answers.Select(a => a.Label)).Distinct().ToArray();
        Assert.Contains("Vitality level 2", labels);
        Assert.Contains("Health level 3", labels);
        Assert.Contains("Metabolism level 3", labels);
    }

    [Fact]
    public void A_level_with_two_requirements_never_offers_the_other_one_as_a_wrong_answer()
    {
        var level = Level(
            "two", "Double", 1,
            traders: [new TraderRequirement("t1", "Ragman", 2), new TraderRequirement("t2", "Mechanic", 2)]);
        var catalog = new QuestionCatalog(_items, []) { HideoutLevels = [level] };
        var questions = Sweep(Kind(catalog, "build-requirement"));
        Assert.Equal(2 * 6, questions.Count);
        foreach (var question in questions)
        {
            var labels = question.Answers.Select(answer => answer.Label).ToArray();
            Assert.False(labels.Contains("Ragman loyalty level 2") && labels.Contains("Mechanic loyalty level 2"));
        }
    }
}
