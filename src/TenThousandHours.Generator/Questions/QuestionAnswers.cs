namespace TenThousandHours.Questions;

internal sealed record AnswerOption(QuizAnswerOption Option, bool IsCorrect);

/// <summary>What every question source shares: building the answers and putting the question together.</summary>
internal static class QuestionAnswers
{
    private const double ComparisonGap = 0.05;

    /// <summary>
    /// How many of the nearest values the others are picked from. A wider step is used only when the nearer values do not
    /// have the known items that the question needs.
    /// </summary>
    private static readonly int[] NearestCandidates = [6, 12, 24, int.MaxValue];

    /// <summary>A question about one item, whose name goes above the picture.</summary>
    public static GeneratedQuizQuestion AboutItem(
        string question,
        QuizItem item,
        string itemName,
        List<AnswerOption> answers,
        Random random) =>
        Create(question, answers, random) with { QuestionItemPageId = item.ImagePageId, ItemName = itemName };

    /// <summary>A question whose answers are the items to choose from ("Which ...?").</summary>
    public static GeneratedQuizQuestion BetweenItems<T>(
        string question,
        IReadOnlyList<T> options,
        T correct,
        Func<T, QuizItem> item,
        Func<T, string> detail,
        Random random)
        where T : class =>
        Create(
            question,
            options
                .Select(option => new AnswerOption(
                    new QuizAnswerOption(item(option).Name, item(option).ImagePageId, detail(option)),
                    ReferenceEquals(option, correct)))
                .ToList(),
            random) with { IsComparison = true };

    public static GeneratedQuizQuestion Create(string question, List<AnswerOption> answers, Random random)
    {
        Shuffle(answers, random);
        return new GeneratedQuizQuestion(
            question,
            answers.Select(answer => answer.Option).ToArray(),
            answers.FindIndex(answer => answer.IsCorrect));
    }

    /// <summary>
    /// Like <see cref="Create"/>, but the last answer stays last ("This is not a valid craft" is always answer 4).
    /// Only the answers before it are shuffled.
    /// </summary>
    public static GeneratedQuizQuestion CreateWithLastFixed(string question, List<AnswerOption> answers, Random random)
    {
        if (answers.Count == 0)
        {
            throw new ArgumentException("A question needs answers.", nameof(answers));
        }

        var shuffled = answers.Take(answers.Count - 1).ToList();
        Shuffle(shuffled, random);
        shuffled.Add(answers[^1]);
        return new GeneratedQuizQuestion(
            question,
            shuffled.Select(answer => answer.Option).ToArray(),
            shuffled.FindIndex(answer => answer.IsCorrect));
    }

    /// <summary>
    /// Four options for a highest/lowest question: the subject and three others with values near it, all different,
    /// mostly items that players know (<see cref="AnswerPicker"/>) and never two colour variants of one item.
    /// Null when there are not enough different values.
    /// </summary>
    public static IReadOnlyList<T>? PickComparison<T>(
        T subject,
        IEnumerable<T> candidates,
        Func<T, double> value,
        Func<T, QuizItem> item,
        Random random)
        where T : class
    {
        var subjectValue = value(subject);
        var byDistance = candidates
            .Where(candidate => item(candidate).VariantKey != item(subject).VariantKey)
            .GroupBy(value)
            .Where(group => group.Key != subjectValue)
            .OrderBy(group => Math.Abs(group.Key - subjectValue))
            .ThenBy(group => group.Key)
            .ToArray();
        if (byDistance.Length < 3)
        {
            return null;
        }

        // One order for all the steps below: the values shuffled, and the items of one value shuffled.
        var shuffled = byDistance
            .Select((group, rank) => (Rank: rank, Options: SampleOptions(group, item, random)))
            .ToArray();
        Shuffle(shuffled, random);

        // Values that hardly differ make a coin toss, so keep some distance when the pool allows it.
        var apart = GetValuesApart(byDistance.Select(group => group.Key), subjectValue);
        foreach (var mix in AnswerPicker.Mixes)
        {
            foreach (var keepDistance in new[] { true, false })
            {
                if (keepDistance && apart.Count < 3)
                {
                    continue;
                }

                var previousReach = 0;
                foreach (var count in NearestCandidates)
                {
                    var reach = !keepDistance ? Math.Min(count, byDistance.Length)
                        : count <= apart.Count ? apart[count - 1] + 1
                        : byDistance.Length;
                    if (reach == previousReach)
                    {
                        continue;
                    }

                    previousReach = reach;
                    var near = shuffled.Where(group => group.Rank < reach).SelectMany(group => group.Options).ToArray();
                    var others = AnswerPicker.Fill(
                        [subject],
                        [near, near, near],
                        item,
                        mix,
                        (left, right) => keepDistance
                            ? AreApart(value(left), value(right))
                            : value(left) != value(right));
                    if (others is not null)
                    {
                        return [subject, .. others];
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// A few items of one value in random order: three different ones per tier are enough to find every possible
    /// question, and keep the search short when 60 helmets have the same class.
    /// </summary>
    private static T[] SampleOptions<T>(IEnumerable<T> group, Func<T, QuizItem> item, Random random)
    {
        var options = group.ToArray();
        Shuffle(options, random);
        return options
            .DistinctBy(option => item(option).VariantKey)
            .GroupBy(option => item(option).Tier)
            .SelectMany(tier => tier.Take(3))
            .OrderBy(option => Array.IndexOf(options, option))
            .ToArray();
    }

    /// <summary>The places (by distance) of values that are all apart from each other and from the start, nearest first.</summary>
    private static List<int> GetValuesApart(IEnumerable<double> byDistance, double start)
    {
        var places = new List<int>();
        var values = new List<double> { start };
        foreach (var (place, next) in byDistance.Index())
        {
            if (values.All(other => AreApart(other, next)))
            {
                places.Add(place);
                values.Add(next);
            }
        }

        return places;
    }

    private static bool AreApart(double left, double right) =>
        left != right && Math.Abs(left - right) >= ComparisonGap * Math.Max(Math.Abs(left), Math.Abs(right));

    /// <summary>
    /// Four different values: the correct one and three wrong ones near it. The correct one's rank (lowest to
    /// highest) is drawn at random, so its place among the values is no hint. Values that exist in the pool go
    /// first, then plausible steps. A large round number gets round neighbours, or it would stand out.
    /// </summary>
    /// <param name="value">The correct answer.</param>
    /// <param name="poolValues">The values of comparable items.</param>
    /// <param name="min">The lowest value an answer may have.</param>
    /// <param name="max">The highest value an answer may have.</param>
    /// <param name="relativeGap">How far apart the answers are at least, as a share of the value.</param>
    /// <param name="smallestStep">The same as a number, for stats that only come in such steps; 0 for none.</param>
    /// <param name="random">The random numbers of this round.</param>
    /// <param name="onlyExisting">
    /// Only values of the pool, never a made-up step. A subject at the edge of the pool then gets all its neighbours
    /// from the side that has them, and fewer than four values come back when the pool has too few.
    /// </param>
    public static List<double> BuildNumberChoices(
        double value,
        IReadOnlyCollection<double> poolValues,
        double min,
        double max,
        double relativeGap,
        double smallestStep,
        Random random,
        bool onlyExisting = false)
    {
        var isRound = IsRoundInteger(value);
        var isWhole = IsWholeNumber(value);
        var gap = Math.Max(isWhole ? Math.Max(1, smallestStep) : smallestStep, Math.Abs(value) * relativeGap);
        var step = isRound ? GetRoundStep(value) : Math.Max(GetPlausibleStep(value), RoundToOneDigit(gap));
        // Values that exist are the answer's neighbours however far they are: a pool of five values has no others.
        var reach = onlyExisting ? double.PositiveInfinity : Math.Max(step * 4, Math.Abs(value) * 0.6);
        var candidates = poolValues
            .Where(candidate => candidate != value
                && Math.Abs(candidate - value) <= reach
                && IsWholeNumber(candidate) == isWhole
                // Real values are all there is: a round answer among them is no tell.
                && (onlyExisting || !isRound || IsRoundInteger(candidate)))
            .Distinct()
            .OrderBy(candidate => Math.Abs(candidate - value))
            .ToArray();

        List<double> Side(int direction, int count)
        {
            var side = new List<double>();
            var last = value;
            foreach (var candidate in candidates)
            {
                if (side.Count < count
                    && candidate >= min
                    && candidate <= max
                    && (candidate - last) * direction >= gap)
                {
                    side.Add(candidate);
                    last = candidate;
                }
            }

            while (!onlyExisting && side.Count < count)
            {
                last = Math.Round(last + step * direction, 4, MidpointRounding.AwayFromZero);
                if (last < min || last > max)
                {
                    break;
                }

                side.Add(last);
            }

            return side;
        }

        var lower = Side(-1, random.Next(4));
        var upper = Side(1, 3 - lower.Count);
        if (lower.Count + upper.Count < 3)
        {
            lower = Side(-1, 3 - upper.Count);
        }

        if (onlyExisting && lower.Count + upper.Count < 3)
        {
            upper = Side(1, 3 - lower.Count);
        }

        return lower.Append(value).Concat(upper).ToList();
    }

    /// <summary>
    /// Four distinct prices in ascending order. The correct price's rank (0 = lowest .. 3 = highest) is drawn
    /// uniformly from the RNG, then the distractors are built below and above it. If the value is too small to
    /// fit that many cheaper options, the rank is lowered to what fits.
    /// </summary>
    internal static (double[] Prices, int CorrectIndex) BuildPriceChoices(double value, string currency, Random random)
    {
        var increment = GetPriceRoundingIncrement(value, currency);
        var correct = Math.Max(increment, RoundToIncrement(value, increment));
        var rank = random.Next(4);

        var lower = BuildPriceSteps(correct, increment, rank, descending: true, random);
        rank = lower.Count;
        var upper = BuildPriceSteps(correct, increment, 3 - rank, descending: false, random);

        // An upper side can always be filled, so lower.Count + upper.Count == 3 here.
        var prices = lower.AsEnumerable().Reverse().Append(correct).Concat(upper).ToArray();
        return (prices, rank);
    }

    private static List<double> BuildPriceSteps(
        double start,
        double increment,
        int count,
        bool descending,
        Random random)
    {
        var steps = new List<double>();
        var exact = start;
        var last = start;
        for (var attempt = 0; steps.Count < count && attempt < 40; attempt++)
        {
            var factor = 1.25 + random.NextDouble() * 0.5;
            exact = descending ? exact / factor : exact * factor;
            var candidate = RoundToIncrement(exact, increment);
            var valid = descending
                ? candidate >= increment && candidate < last
                : candidate > last;
            if (valid)
            {
                steps.Add(candidate);
                last = candidate;
            }
            else if (descending && exact < increment)
            {
                break;
            }
        }

        // Upper side must always be completable: fall back to fixed increments.
        while (!descending && steps.Count < count)
        {
            last += increment;
            steps.Add(last);
        }

        return steps;
    }

    private static double GetPriceRoundingIncrement(double value, string currency)
    {
        var absoluteValue = Math.Abs(value);
        if (!StringComparer.OrdinalIgnoreCase.Equals(currency, "RUB"))
        {
            return absoluteValue >= 1_000 ? 100
                : absoluteValue >= 100 ? 10
                : absoluteValue >= 20 ? 5
                : absoluteValue >= 5 ? 1
                : absoluteValue >= 1 ? 0.5
                : 0.1;
        }

        return absoluteValue >= 100_000 ? 10_000
            : absoluteValue >= 5_000 ? 1_000
            : absoluteValue >= 500 ? 100
            : absoluteValue >= 50 ? 10
            : absoluteValue >= 5 ? 1
            : 0.1;
    }

    private static double RoundToIncrement(double value, double increment) =>
        Math.Round(value / increment, MidpointRounding.AwayFromZero) * increment;

    private static double GetRoundStep(double value)
    {
        var quantum = Math.Abs(value) < 1_000 ? 50 : Math.Pow(10, Math.Floor(Math.Log10(Math.Abs(value))) - 1);
        return Math.Max(quantum, Math.Round(Math.Abs(value) * 0.25 / quantum) * quantum);
    }

    private static double GetPlausibleStep(double value)
    {
        if (IsWholeNumber(value))
        {
            return 1;
        }

        var absoluteValue = Math.Abs(value);
        return absoluteValue >= 10 ? 0.5
            : absoluteValue >= 1 ? 0.1
            : absoluteValue >= 0.1 ? 0.05
            : 0.01;
    }

    private static double RoundToOneDigit(double value)
    {
        if (value <= 0)
        {
            return 0;
        }

        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        return Math.Ceiling(value / magnitude - 0.0000001) * magnitude;
    }

    internal static bool IsRoundInteger(double value) =>
        Math.Abs(value) >= 100
        && IsWholeNumber(value)
        && Math.Abs(value % 10) < 0.0000001;

    internal static bool IsWholeNumber(double value) =>
        Math.Abs(value - Math.Round(value)) < 0.0000001;

    public static void Shuffle<T>(IList<T> values, Random random)
    {
        for (var index = values.Count - 1; index > 0; index--)
        {
            var swapIndex = random.Next(index + 1);
            (values[index], values[swapIndex]) = (values[swapIndex], values[index]);
        }
    }
}
