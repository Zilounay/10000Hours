using TenThousandHours.Services;

namespace TenThousandHours.Questions;

/// <summary>
/// Turns a category's running counter (its "turn") into a question: the groups rotate equally, then the kinds
/// within a group, and each kind walks its shuffled pool. An item is therefore not the subject of a kind again
/// before the rest of that pool has been used (<see cref="PoolWalk"/>: obscure items have turns of their own).
/// </summary>
internal sealed class QuestionRotation
{
    // Only questions from the same hour are refused, so one subject more than that always has a new one.
    private const int MaxAttemptsPerKind = RoundExporter.RoundsPerHour + 1;

    private readonly IReadOnlyList<QuestionGroup> _groups;

    // Per group: the kind (index, occurrence within one cycle) of each turn of a cycle. Weight 1 everywhere gives the
    // plain kind-by-kind rotation.
    private readonly IReadOnlyList<(int Kind, int Occurrence)[]> _slots;

    public QuestionRotation(IQuestionSource source, QuestionCatalog catalog)
    {
        _groups = source.CreateGroups(catalog)
            .Select(group => group with { Kinds = group.Kinds.Where(kind => kind.PoolSize > 0).ToArray() })
            .Where(group => group.Kinds.Count > 0)
            .ToArray();
        _slots = _groups.Select(group => Slots(group.Kinds)).ToArray();
    }

    // Spreads each kind's turns evenly over the cycle; ties go to the earlier kind.
    private static (int Kind, int Occurrence)[] Slots(IReadOnlyList<QuestionKind> kinds) =>
        kinds
            .SelectMany((kind, index) => Enumerable.Range(0, kind.Weight)
                .Select(occurrence => (Kind: index, Occurrence: occurrence, Position: (occurrence + 0.5) / kind.Weight)))
            .OrderBy(slot => slot.Position)
            .ThenBy(slot => slot.Kind)
            .Select(slot => (slot.Kind, slot.Occurrence))
            .ToArray();

    /// <param name="turn">How often the category was scheduled before this round.</param>
    /// <param name="isFallback">
    /// The category fills in for another one. It then takes subjects from elsewhere in the pool, so that its own
    /// next turn still has its question.
    /// </param>
    /// <param name="random">The random numbers of this round.</param>
    /// <param name="accept">Refuses a question that was already asked.</param>
    public GeneratedQuizQuestion? Create(
        long turn,
        bool isFallback,
        Random random,
        Func<GeneratedQuizQuestion, bool> accept)
    {
        if (_groups.Count == 0)
        {
            return null;
        }

        var groupIndex = (int)(turn % _groups.Count);
        var groupTurn = turn / _groups.Count;
        var kinds = _groups[groupIndex].Kinds;
        var slots = _slots[groupIndex];
        // Each group starts at another slot, so neighbouring turns differ in kind too.
        var (kindIndex, occurrence) = slots[(int)((groupTurn + groupIndex) % slots.Length)];
        var step = groupTurn / slots.Length * kinds[kindIndex].Weight + occurrence;

        var question = Ask(kinds, kindIndex, step, isFallback ? 1 : 0, random, accept);
        if (question is not null)
        {
            return question;
        }

        // The planned kind has nothing (new) to ask: try the category's other kinds.
        for (var groupOffset = 0; groupOffset < _groups.Count; groupOffset++)
        {
            var otherKinds = _groups[(groupIndex + groupOffset) % _groups.Count].Kinds;
            for (var kindOffset = groupOffset == 0 ? 1 : 0; kindOffset < otherKinds.Count; kindOffset++)
            {
                question = Ask(otherKinds, (kindIndex + kindOffset) % otherKinds.Count, step, 1, random, accept);
                if (question is not null)
                {
                    return question;
                }
            }
        }

        return null;
    }

    private static GeneratedQuizQuestion? Ask(
        IReadOnlyList<QuestionKind> kinds,
        int kindIndex,
        long step,
        int firstAttempt,
        Random random,
        Func<GeneratedQuizQuestion, bool> accept)
    {
        var kind = kinds[kindIndex];
        var attempts = Math.Min(kind.PoolSize, MaxAttemptsPerKind);
        for (var attempt = firstAttempt; attempt <= attempts; attempt++)
        {
            var question = kind.Ask(kind.SubjectAt(step, attempt, kindIndex, kinds.Count), random);
            if (question is not null && accept(question))
            {
                return question;
            }
        }

        return null;
    }
}
