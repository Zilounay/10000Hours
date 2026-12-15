using Microsoft.Extensions.Logging;
using TenThousandHours.Data;
using TenThousandHours.Questions;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>Walking the pools, the fallback and the hour without repeats (T21), with made-up sources.</summary>
public sealed class QuestionRotationTests : IAsyncLifetime
{
    private static readonly QuestionCatalog NoCatalog = new([], []);

    private readonly TestCatalog _catalog = new();

    public async ValueTask InitializeAsync() => await _catalog.SaveAsync(TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => _catalog.DisposeAsync();

    private sealed class FakeSource(string category, params QuestionGroup[] groups) : IQuestionSource
    {
        public string Category => category;

        public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) => groups;
    }

    private static QuestionKind Kind(string name, int poolSize, bool fails = false) =>
        QuestionKind.Create(
            name,
            Enumerable.Range(1, poolSize),
            subject => subject.ToString(),
            (subject, _) => fails
                ? null
                : new GeneratedQuizQuestion(
                    name,
                    [new("a"), new("b"), new("c"), new("d")],
                    0,
                    ItemName: $"{name} {subject}"));

    private static List<GeneratedQuizQuestion> Take(IQuestionSource source, int turns)
    {
        var rotation = new QuestionRotation(source, NoCatalog);
        return Enumerable.Range(0, turns)
            .Select(turn => rotation.Create(turn, isFallback: false, new Random(turn), _ => true)!)
            .ToList();
    }

    [Fact]
    public void Groups_and_the_kinds_inside_them_take_equal_turns()
    {
        var source = new FakeSource(
            "ammo",
            new QuestionGroup("one", [Kind("1a", 50), Kind("1b", 50)]),
            new QuestionGroup("two", [Kind("2a", 50), Kind("2b", 50), Kind("2c", 50)]),
            new QuestionGroup("empty", [Kind("3a", 0)]));
        var counts = Take(source, 24)
            .GroupBy(question => question.Question)
            .ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(6, counts["1a"]);
        Assert.Equal(6, counts["1b"]);
        Assert.Equal(4, counts["2a"]);
        Assert.Equal(4, counts["2b"]);
        Assert.Equal(4, counts["2c"]);
        Assert.Equal(5, counts.Count);
    }

    [Fact]
    public void A_subject_comes_back_only_after_the_rest_of_its_pool()
    {
        var names = Take(new FakeSource("ammo", new QuestionGroup("one", [Kind("k", 37)])), 37 * 4)
            .Select(question => question.ItemName)
            .ToArray();
        for (var start = 0; start + 37 <= names.Length; start++)
        {
            Assert.Equal(37, names.Skip(start).Take(37).Distinct().Count());
        }

        Assert.NotEqual(Enumerable.Range(1, 37).Select(subject => $"k {subject}"), names.Take(37));
    }

    [Fact]
    public async Task Another_category_fills_in_when_one_has_nothing_to_ask()
    {
        var generator = TestCatalog.CreateGenerator(
            _catalog,
            new Dictionary<string, int> { ["ammo"] = 1, ["parts"] = 1, ["weight"] = 1 },
            [
                new FakeSource("ammo", new QuestionGroup("g", [Kind("ammo", 500)])),
                new FakeSource("parts"),
                new FakeSource("weight", new QuestionGroup("g", [Kind("weight", 20, fails: true)]))
            ]);
        var identities = new HashSet<string>();
        for (var round = 180_000L; round < 180_180; round++)
        {
            var question = await generator.GenerateAsync(
                RoundExporter.GameSlug, round, TestContext.Current.CancellationToken);
            Assert.NotNull(question);
            Assert.Equal("ammo", question.Category);
            Assert.True(identities.Add(question.Identity));
        }
    }

    [Fact]
    public async Task There_is_no_question_only_when_every_category_fails()
    {
        // 20 different questions in all, so the hour runs out of them after 20 rounds.
        var generator = TestCatalog.CreateGenerator(
            _catalog,
            new Dictionary<string, int> { ["ammo"] = 3, ["parts"] = 1 },
            [
                new FakeSource("ammo", new QuestionGroup("g", [Kind("ammo", 5), Kind("ammo2", 5)])),
                new FakeSource("parts", new QuestionGroup("g", [Kind("parts", 10)]))
            ]);
        var questions = new List<GeneratedQuizQuestion?>();
        for (var round = 180_000L; round < 180_180; round++)
        {
            questions.Add(await generator.GenerateAsync(
                RoundExporter.GameSlug, round, TestContext.Current.CancellationToken));
        }

        var asked = questions.OfType<GeneratedQuizQuestion>().ToArray();
        Assert.Equal(20, asked.Length);
        Assert.Equal(20, asked.Select(question => question.Identity).Distinct().Count());
        Assert.All(questions.Take(20), Assert.NotNull);
    }

    // ---- T43: recipes, picture keys and the fixed last answer ----

    private const string CraftText = "What do these components craft into at the Workbench?";

    private static GeneratedQuizQuestion Craft(params RecipePart[] recipe) =>
        new(CraftText, [new("a"), new("b"), new("c"), new("This is not a valid craft")], 0, Recipe: recipe);

    private static RecipePart Part(string label, int count = 1, bool tool = false) => new(label, count, null, tool);

    [Fact]
    public async Task Craft_questions_with_different_recipes_are_different_questions_in_one_hour()
    {
        // Two recipes only. The same text and no item name: without the recipe in the identity the hour would get one.
        var recipes = new[]
        {
            new[] { Part("Pack of sugar", 2), Part("Screwdriver", tool: true) },
            new[] { Part("Pack of sugar", 3), Part("Screwdriver", tool: true) }
        };
        var generator = TestCatalog.CreateGenerator(
            _catalog,
            new Dictionary<string, int> { ["crafts"] = 1 },
            [
                new FakeSource(
                    "crafts",
                    new QuestionGroup(
                        "g",
                        [QuestionKind.Create("craft-into", [0, 1], subject => $"{subject}", (subject, _) => Craft(recipes[subject]))]))
            ]);

        var hour = new List<GeneratedQuizQuestion>();
        for (var round = 180_000L; round < 180_180; round++)
        {
            if (await generator.GenerateAsync(RoundExporter.GameSlug, round, TestContext.Current.CancellationToken) is { } question)
            {
                hour.Add(question);
            }
        }

        Assert.Equal(2, hour.Count);
        Assert.Equal(2, hour.Select(question => question.Recipe![0].Count).Distinct().Count());
    }

    [Fact]
    public void The_identity_includes_the_recipe_and_the_picture_key()
    {
        var sugar = Craft(Part("Pack of sugar", 2), Part("Screwdriver", tool: true));
        Assert.Equal(sugar.Identity, Craft(Part("Pack of sugar", 2), Part("Screwdriver", tool: true)).Identity);
        Assert.NotEqual(sugar.Identity, Craft(Part("Pack of sugar", 3), Part("Screwdriver", tool: true)).Identity);
        Assert.NotEqual(sugar.Identity, Craft(Part("Pack of sugar", 2), Part("Screwdriver")).Identity);
        Assert.NotEqual(sugar.Identity, Craft(Part("Pack of sugar", 2), Part("Bolts", tool: true)).Identity);
        Assert.NotEqual(sugar.Identity, (sugar with { Recipe = null }).Identity);

        GeneratedQuizQuestion NameThis(string key) =>
            new("What is this item called?", [new("a"), new("b"), new("c"), new("d")], 0, QuestionImageKey: key);
        Assert.Equal(NameThis("clean:1").Identity, NameThis("clean:1").Identity);
        Assert.NotEqual(NameThis("clean:1").Identity, NameThis("clean:2").Identity);

        // Questions without either keep the identity they had.
        var plain = new GeneratedQuizQuestion("Q", [new("a")], 0, ItemName: "M855A1");
        Assert.Equal("Q\nM855A1", plain.Identity);
    }

    [Fact]
    public void A_recipe_outside_the_contract_is_refused()
    {
        Assert.True(QuizQuestionGenerator.HasValidRecipe(new GeneratedQuizQuestion("Q", [new("a")], 0)));
        Assert.True(QuizQuestionGenerator.HasValidRecipe(Craft([.. Enumerable.Range(1, 7).Select(index => Part($"P{index}"))])));
        Assert.False(QuizQuestionGenerator.HasValidRecipe(Craft([.. Enumerable.Range(1, 8).Select(index => Part($"P{index}"))])));
        Assert.False(QuizQuestionGenerator.HasValidRecipe(Craft()));
        Assert.False(QuizQuestionGenerator.HasValidRecipe(Craft(Part("Bolts", 0))));
        Assert.False(QuizQuestionGenerator.HasValidRecipe(Craft(Part(" "))));
    }

    [Fact]
    public void The_last_answer_stays_last_and_the_others_are_shuffled()
    {
        var firstPlaces = new HashSet<string>();
        for (var seed = 0; seed < 200; seed++)
        {
            var correct = seed % 4;
            var answers = new[] { "Item 1", "Item 2", "Item 3", "This is not a valid craft" }
                .Select((label, index) => new AnswerOption(new QuizAnswerOption(label), index == correct))
                .ToList();

            var question = QuestionAnswers.CreateWithLastFixed(CraftText, answers, new Random(seed));

            Assert.Equal(4, question.Answers.Count);
            Assert.Equal("This is not a valid craft", question.Answers[3].Label);
            Assert.Equal(answers[correct].Option.Label, question.Answers[question.CorrectAnswerIndex].Label);
            Assert.Equal(correct == 3, question.CorrectAnswerIndex == 3);
            Assert.Equal(["Item 1", "Item 2", "Item 3"], question.Answers.Take(3).Select(answer => answer.Label).Order());
            firstPlaces.Add(question.Answers[0].Label);
        }

        Assert.Equal(3, firstPlaces.Count);
    }

    [Fact]
    public void A_category_without_a_source_is_logged_once()
    {
        var logger = new ListLogger();
        _ = new QuizQuestionGenerator(
            _catalog,
            new QuestionWeights(TestCatalog.PlanWeights),
            logger,
            QuestionSources.All.Where(source => source.Category != "quests"));
        Assert.Contains("quests", Assert.Single(logger.Messages));
    }

    private sealed class ListLogger : ILogger<QuizQuestionGenerator>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
