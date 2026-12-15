using System.Globalization;

namespace TenThousandHours.Questions.Sources;

/// <summary>
/// What a trader's loyalty level needs: the reputation and the player level (no money since the game's 1.0). This is the
/// one category that names the loyalty level. Fence and Ref are left out, and so are the traders with a single level.
/// Level 1 needs nothing, so the questions are about level 2 and up.
/// </summary>
internal sealed class TraderLevelSource : IQuestionSource
{
    private static readonly string[] ExcludedTraders = ["Fence", "Ref"];

    public string Category => "trader-levels";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog)
    {
        var levels = catalog.TraderLevels
            .Where(level => level.TraderLevelCount >= 2
                && !ExcludedTraders.Contains(level.Trader, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        var subjects = levels.Where(level => level.Level >= 2).ToArray();
        return
        [
            new QuestionGroup("trader levels",
            [
                Kind("reputation", subjects, levels, level => level.RequiredReputation, Reputation, ReputationAlternatives,
                    "What reputation do you need for loyalty level {0} with {1}?"),
                Kind("player-level", subjects, levels, level => level.RequiredPlayerLevel, Number, PlayerLevelAlternatives,
                    "What player level do you need for loyalty level {0} with {1}?")
            ])
        ];
    }

    /// <summary>The pool of each kind, for checks and reports.</summary>
    internal static IReadOnlyDictionary<string, int> PoolSizes(QuestionCatalog catalog) =>
        new TraderLevelSource().CreateGroups(catalog).Single().Kinds.ToDictionary(kind => kind.Name, kind => kind.PoolSize);

    internal static string Reputation(double value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Number(double value) => value.ToString("0", CultureInfo.InvariantCulture);

    private static QuestionKind Kind(
        string name,
        IReadOnlyList<QuizTraderLevel> subjects,
        IReadOnlyList<QuizTraderLevel> all,
        Func<QuizTraderLevel, double> value,
        Func<double, string> format,
        Func<double, IEnumerable<double>> alternatives,
        string text) =>
        QuestionKind.Create(
            name,
            subjects,
            level => level.Key,
            (level, random) =>
            {
                var correct = format(value(level));
                var wrong = new List<string>();

                // The other traders' values at the same level come first, then the nearest invented ones.
                var sameLevel = all
                    .Where(other => other.Level == level.Level && other.TraderId != level.TraderId)
                    .Select(other => format(value(other)))
                    .Where(label => label != correct)
                    .Distinct()
                    .ToList();
                QuestionAnswers.Shuffle(sameLevel, random);
                wrong.AddRange(sameLevel.Take(3));
                foreach (var label in alternatives(value(level)).Select(format))
                {
                    if (wrong.Count == 3)
                    {
                        break;
                    }

                    if (label != correct && !wrong.Contains(label))
                    {
                        wrong.Add(label);
                    }
                }

                if (wrong.Count < 3)
                {
                    return null;
                }

                return QuestionAnswers.Create(
                    string.Format(CultureInfo.InvariantCulture, text, level.Level, level.Trader),
                    wrong
                        .Select(label => new AnswerOption(new QuizAnswerOption(label), false))
                        .Append(new AnswerOption(new QuizAnswerOption(correct), true))
                        .ToList(),
                    random);
            });

    // Steps of 0.1 around the value, nearest first (never below zero).
    private static IEnumerable<double> ReputationAlternatives(double value) =>
        Enumerable.Range(1, 30)
            .SelectMany(step => new[] { Math.Round(value + (step * 0.1), 2), Math.Round(value - (step * 0.1), 2) })
            .Where(candidate => candidate >= 0);

    // One to three levels up or down (never below 1).
    private static IEnumerable<double> PlayerLevelAlternatives(double value) =>
        Enumerable.Range(1, 6)
            .SelectMany(step => new[] { value + step, value - step })
            .Where(candidate => candidate >= 1);
}
