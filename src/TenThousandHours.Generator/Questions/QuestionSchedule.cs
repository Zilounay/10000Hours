namespace TenThousandHours.Questions;

/// <summary>
/// The fixed loop of categories. One cycle holds each category exactly as often as its weight, spread out, and
/// repeats for ever. Everything follows from the round number.
/// </summary>
public sealed class QuestionSchedule
{
    private const int MaxTrials = 2_000;
    private const int MinTrials = 20;
    private const int MaxSteps = 2_000_000;

    private readonly int[] _turnInCycle;
    private readonly Dictionary<string, int> _counts;

    private QuestionSchedule(string[] cycle)
    {
        Cycle = cycle;
        _counts = [];
        _turnInCycle = new int[cycle.Length];
        for (var slot = 0; slot < cycle.Length; slot++)
        {
            _turnInCycle[slot] = _counts.GetValueOrDefault(cycle[slot]);
            _counts[cycle[slot]] = _turnInCycle[slot] + 1;
        }
    }

    public IReadOnlyList<string> Cycle { get; }

    public IReadOnlyCollection<string> Categories => _counts.Keys;

    /// <summary>Which category a round asks about, and how often that category was scheduled before it.</summary>
    public (string Category, long Turn) At(long round)
    {
        var slot = (int)(round % Cycle.Count);
        var category = Cycle[slot];
        return (category, round / Cycle.Count * _counts[category] + _turnInCycle[slot]);
    }

    /// <summary>The turn another category will have at its next slot after this round.</summary>
    public long NextTurn(string category, long round)
    {
        for (var next = round + 1; ; next++)
        {
            var (candidate, turn) = At(next);
            if (candidate == category)
            {
                return turn;
            }
        }
    }

    /// <summary>
    /// Smooth weighted round-robin: every step each category gains its weight, and the one with the most credit is
    /// next and pays the sum. The result depends on the credits at the start, so this tries many (from a fixed
    /// seed) and keeps the cycle with the best spread.
    /// </summary>
    public static QuestionSchedule Create(QuestionWeights weights, IEnumerable<string> categories)
    {
        // The order of the fixed category list, so the cycle does not depend on the order in the settings.
        var available = categories.ToHashSet(StringComparer.Ordinal);
        var names = QuestionWeights.Categories
            .Where(category => available.Contains(category) && weights[category] > 0)
            .ToArray();
        if (names.Length == 0)
        {
            throw new ArgumentException(
                $"{QuestionWeights.ConfigurationSection}: no category with a weight above 0 has questions.");
        }

        var steps = names.Select(name => weights[name]).ToArray();
        var length = steps.Sum();
        var random = new Random(1);
        var trials = Math.Clamp(MaxSteps / length, MinTrials, MaxTrials);

        // All zero is the classic start; it always gives exact counts.
        var best = CreateCycle(names, steps, length, new double[names.Length])!;
        var bestSpread = GetSpread(best, names);
        for (var trial = 0; trial < trials; trial++)
        {
            var credits = names.Select(_ => random.NextDouble() * length).ToArray();
            if (CreateCycle(names, steps, length, credits) is { } cycle
                && GetSpread(cycle, names) is var spread
                && spread.CompareTo(bestSpread) > 0)
            {
                best = cycle;
                bestSpread = spread;
            }
        }

        return new QuestionSchedule(best);
    }

    /// <summary>Null when the start credits do not give every category its exact count.</summary>
    private static string[]? CreateCycle(string[] names, int[] steps, int length, double[] credits)
    {
        var counts = new int[names.Length];
        var cycle = new string[length];
        for (var slot = 0; slot < length; slot++)
        {
            var next = 0;
            for (var index = 0; index < names.Length; index++)
            {
                credits[index] += steps[index];
                if (credits[index] > credits[next])
                {
                    next = index;
                }
            }

            credits[next] -= length;
            counts[next]++;
            cycle[slot] = names[next];
        }

        return counts.SequenceEqual(steps) ? cycle : null;
    }

    /// <summary>First the smallest distance within a category, then within a family, then the overall evenness.</summary>
    private static (int Category, int Family, double Evenness) GetSpread(string[] cycle, string[] names)
    {
        var categories = names.Select(name => GetDistance(cycle, category => category == name)).ToArray();
        var families = QuestionWeights.Families
            .Select(family => GetDistance(cycle, family.Contains))
            .ToArray();
        return (
            categories.Min(distance => distance.Smallest),
            families.Min(distance => distance.Smallest),
            categories.Concat(families).Sum(distance => distance.Evenness));
    }

    /// <summary>
    /// The smallest step between two matching slots, also across the end of the cycle (2 means one other question
    /// in between), and the same as a share of the best possible step.
    /// </summary>
    internal static (int Smallest, double Evenness) GetDistance(IReadOnlyList<string> cycle, Func<string, bool> matches)
    {
        var slots = Enumerable.Range(0, cycle.Count).Where(slot => matches(cycle[slot])).ToArray();
        if (slots.Length < 2)
        {
            return (cycle.Count, 1);
        }

        var smallest = slots
            .Select((slot, index) => index + 1 < slots.Length
                ? slots[index + 1] - slot
                : slots[0] + cycle.Count - slot)
            .Min();
        return (smallest, smallest * (double)slots.Length / cycle.Count);
    }
}
