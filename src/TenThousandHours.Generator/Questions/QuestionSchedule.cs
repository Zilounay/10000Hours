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
    private const int MaxPasses = 20;
    private const int WantedCategoryDistance = 6;
    private const int WantedFamilyDistance = 3;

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

        Improve(best, bestSpread, names);
        return new QuestionSchedule(best);
    }

    /// <summary>
    /// Hill climbing on the best random cycle: swapping two slots keeps every count exact, and a swap is kept only
    /// when the spread gets strictly better, so the result is never worse than the random pick. The pairs are tried
    /// in a fixed order, so the cycle still depends on the weights alone. Random starts alone found a good distance
    /// within each category but left some families (such as hideout, crafts and barters) close together.
    /// </summary>
    private static void Improve(string[] cycle, (int Category, int Family, int Smallest, double Evenness) spread, string[] names)
    {
        for (var pass = 0; pass < MaxPasses; pass++)
        {
            var improved = false;
            for (var first = 0; first < cycle.Length; first++)
            {
                for (var second = first + 1; second < cycle.Length; second++)
                {
                    if (cycle[first] == cycle[second])
                    {
                        continue;
                    }

                    (cycle[first], cycle[second]) = (cycle[second], cycle[first]);
                    var swapped = GetSpread(cycle, names);
                    if (swapped.CompareTo(spread) > 0)
                    {
                        spread = swapped;
                        improved = true;
                    }
                    else
                    {
                        (cycle[first], cycle[second]) = (cycle[second], cycle[first]);
                    }
                }
            }

            if (!improved)
            {
                return;
            }
        }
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

    /// <summary>
    /// First how little the categories fall short of the wanted distance (5 other questions in between), then the
    /// same for the families (2 in between), then the smallest distance of any category, then the overall evenness. A shortfall is added up over every gap, so
    /// a swap that fixes one close pair counts even while another pair is still too close; a plain smallest distance
    /// stalls there. A longer distance than wanted costs nothing, so one category cannot crowd out a family; the
    /// evenness still rewards it.
    /// </summary>
    private static (int Category, int Family, int Smallest, double Evenness) GetSpread(string[] cycle, string[] names)
    {
        var categories = names.Select(name => GetDistance(cycle, category => category == name)).ToArray();
        var families = QuestionWeights.Families
            .Select(family => GetDistance(cycle, family.Contains))
            .ToArray();
        return (
            -names.Sum(name => GetShortfall(cycle, category => category == name, WantedCategoryDistance)),
            -QuestionWeights.Families.Sum(family => GetShortfall(cycle, family.Contains, WantedFamilyDistance)),
            categories.Min(distance => distance.Smallest),
            categories.Concat(families).Sum(distance => distance.Evenness));
    }

    /// <summary>How far the steps between matching slots, also across the end of the cycle, fall short of wanted.</summary>
    private static int GetShortfall(string[] cycle, Func<string, bool> matches, int wanted)
    {
        var slots = Enumerable.Range(0, cycle.Length).Where(slot => matches(cycle[slot])).ToArray();
        if (slots.Length < 2)
        {
            return 0;
        }

        var shortfall = 0;
        for (var index = 0; index < slots.Length; index++)
        {
            var step = index + 1 < slots.Length ? slots[index + 1] - slots[index] : slots[0] + cycle.Length - slots[index];
            shortfall += Math.Max(0, wanted - step);
        }

        return shortfall;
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
