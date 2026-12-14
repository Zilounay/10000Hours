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
