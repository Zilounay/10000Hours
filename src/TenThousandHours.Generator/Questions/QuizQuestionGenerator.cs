using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TenThousandHours.Data;
using TenThousandHours.Services;

namespace TenThousandHours.Questions;

/// <param name="ImageKey">
/// A picture that is not the item's tile, such as <c>clean:{pageId}</c> (an <c>ExtraImages</c> key). It wins over
/// <paramref name="ItemPageId"/> for the picture.
/// </param>
public sealed record QuizAnswerOption(
    string Label,
    long? ItemPageId = null,
    string? RevealDetail = null,
    string? ImageKey = null);

/// <summary>One item of a recipe shown with the question (a craft or a barter).</summary>
/// <param name="Count">A whole number, at least 1.</param>
/// <param name="ItemPageId">The page whose tile is the part's picture; null for none.</param>
/// <param name="IsTool">The item is not used up.</param>
public sealed record RecipePart(string Label, int Count, long? ItemPageId, bool IsTool);

/// <param name="ItemName">The item the question is about; null when it is not about one item.</param>
/// <param name="IsComparison">The answers are the items to choose from, so they are part of the question.</param>
/// <param name="Category">Filled in by the generator.</param>
/// <param name="Recipe">
/// The recipe shown with the question, at most <see cref="QuizQuestionGenerator.MaxRecipeParts"/> parts in feed order.
/// The hour file then has no picture and no item name for the question.
/// </param>
/// <param name="QuestionImageKey">
/// A picture that is not the item's tile, such as <c>clean:{pageId}</c>. It wins over
/// <paramref name="QuestionItemPageId"/>.
/// </param>
public sealed record GeneratedQuizQuestion(
    string Question,
    IReadOnlyList<QuizAnswerOption> Answers,
    int CorrectAnswerIndex,
    long? QuestionItemPageId = null,
    string? ItemName = null,
    bool IsComparison = false,
    string? Category = null,
    IReadOnlyList<RecipePart>? Recipe = null,
    string? QuestionImageKey = null)
{
    /// <summary>
    /// Two questions with the same identity are the same question to a player. The picture key and the recipe are
    /// part of it: "What do these components craft into?" has the same text and no item name for every recipe.
    /// </summary>
    internal string Identity
    {
        get
        {
            var identity = IsComparison
                ? string.Join('\n', Answers.Select(answer => answer.Label).Order(StringComparer.Ordinal).Prepend(Question))
                : $"{Question}\n{ItemName}";
            if (QuestionImageKey is not null)
            {
                identity += $"\nimage:{QuestionImageKey}";
            }

            if (Recipe is not null)
            {
                identity += "\nrecipe:" + string.Join(
                    '|',
                    Recipe.Select(part => $"{part.Count}x {part.Label} ({part.ItemPageId}){(part.IsTool ? " tool" : string.Empty)}"));
            }

            return identity;
        }
    }
}

/// <summary>
/// The question of a round. It follows from the round number, the catalog and the weights alone:
/// <see cref="QuestionSchedule"/> gives the category and its running counter, and that category's
/// <see cref="QuestionRotation"/> turns the counter into a question. To keep an hour file free of repeats, the
/// hour is always worked out from its first round.
/// </summary>
public sealed class QuizQuestionGenerator
{
    /// <summary>The most parts a recipe may have (the data contract; the site shows at most this many).</summary>
    public const int MaxRecipeParts = 7;

    private const int RoundsPerHour = RoundExporter.RoundsPerHour;

    private readonly IDbContextFactory<CatalogDbContext> _dbContextFactory;
    private readonly IReadOnlyDictionary<string, IQuestionSource> _sources;
    private readonly object _lock = new();
    private Lazy<Task<IReadOnlyDictionary<string, QuestionRotation>>> _rotations;
    private CachedHour? _hour;

    public QuizQuestionGenerator(
        IDbContextFactory<CatalogDbContext> dbContextFactory,
        QuestionWeights weights,
        ILogger<QuizQuestionGenerator> logger)
        : this(dbContextFactory, weights, logger, QuestionSources.All)
    {
    }

    internal QuizQuestionGenerator(
        IDbContextFactory<CatalogDbContext> dbContextFactory,
        QuestionWeights weights,
        ILogger<QuizQuestionGenerator> logger,
        IEnumerable<IQuestionSource> sources)
    {
        _dbContextFactory = dbContextFactory;
        _sources = sources.ToDictionary(source => source.Category, StringComparer.Ordinal);
        Schedule = QuestionSchedule.Create(weights, _sources.Keys);
        _rotations = CreateRotations();

        foreach (var category in QuestionWeights.Categories)
        {
            if (weights[category] > 0 && !_sources.ContainsKey(category))
            {
                logger.LogWarning(
                    "Category {Category} has weight {Weight} but no question source yet; it is left out of the cycle.",
                    category,
                    weights[category]);
            }
        }
    }

    public QuestionSchedule Schedule { get; }

    public void RefreshCatalog()
    {
        lock (_lock)
        {
            _rotations = CreateRotations();
            _hour = null;
        }
    }

    public async Task<GeneratedQuizQuestion?> GenerateAsync(
        string gameSlug,
        long roundNumber,
        CancellationToken cancellationToken = default)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(gameSlug, RoundExporter.GameSlug))
        {
            return null;
        }

        Lazy<Task<IReadOnlyDictionary<string, QuestionRotation>>> lazyRotations;
        lock (_lock)
        {
            lazyRotations = _rotations;
        }

        var rotations = await lazyRotations.Value.WaitAsync(cancellationToken);
        var hour = roundNumber / RoundsPerHour;
        CachedHour? cached;
        lock (_lock)
        {
            cached = _hour;
        }

        if (cached is null || cached.Hour != hour || !ReferenceEquals(cached.Rotations, rotations))
        {
            cached = new CachedHour(hour, rotations, GenerateHour(hour, rotations));
            lock (_lock)
            {
                _hour = cached;
            }
        }

        return cached.Questions[roundNumber % RoundsPerHour];
    }

    private GeneratedQuizQuestion?[] GenerateHour(
        long hour,
        IReadOnlyDictionary<string, QuestionRotation> rotations)
    {
        var asked = new HashSet<string>(StringComparer.Ordinal);
        var questions = new GeneratedQuizQuestion?[RoundsPerHour];
        for (var index = 0; index < RoundsPerHour; index++)
        {
            var round = hour * RoundsPerHour + index;
            questions[index] = GenerateRound(
                round,
                rotations,
                question => HasValidRecipe(question) && asked.Add(question.Identity));
        }

        return questions;
    }

    /// <summary>A recipe that the data contract does not allow is refused, so another subject is asked instead.</summary>
    internal static bool HasValidRecipe(GeneratedQuizQuestion question) =>
        question.Recipe is null
        || (question.Recipe.Count is > 0 and <= MaxRecipeParts
            && question.Recipe.All(part => part.Count > 0 && !string.IsNullOrWhiteSpace(part.Label)));

    private GeneratedQuizQuestion? GenerateRound(
        long round,
        IReadOnlyDictionary<string, QuestionRotation> rotations,
        Func<GeneratedQuizQuestion, bool> accept)
    {
        var random = new Random(CreateSeed(round));
        var (category, turn) = Schedule.At(round);
        var question = rotations[category].Create(turn, isFallback: false, random, accept);
        if (question is not null)
        {
            return question with { Category = category };
        }

        var others = Schedule.Categories
            .Where(other => other != category)
            .Order(StringComparer.Ordinal)
            .ToArray();
        QuestionAnswers.Shuffle(others, random);
        foreach (var other in others)
        {
            question = rotations[other].Create(Schedule.NextTurn(other, round), isFallback: true, random, accept);
            if (question is not null)
            {
                return question with { Category = other };
            }
        }

        return null;
    }

    private Lazy<Task<IReadOnlyDictionary<string, QuestionRotation>>> CreateRotations() =>
        new(async () =>
        {
            var catalog = await QuestionCatalog.LoadAsync(_dbContextFactory);
            return Schedule.Categories.ToDictionary(
                category => category,
                category => new QuestionRotation(_sources[category], catalog));
        });

    private static int CreateSeed(long roundNumber)
    {
        unchecked
        {
            var hash = 2166136261;
            foreach (var character in RoundExporter.GameSlug)
            {
                hash = (hash ^ character) * 16777619;
            }

            for (var shift = 0; shift < 64; shift += 8)
            {
                hash = (hash ^ (byte)(roundNumber >> shift)) * 16777619;
            }

            return (int)hash;
        }
    }

    private sealed record CachedHour(
        long Hour,
        IReadOnlyDictionary<string, QuestionRotation> Rotations,
        GeneratedQuizQuestion?[] Questions);
}
