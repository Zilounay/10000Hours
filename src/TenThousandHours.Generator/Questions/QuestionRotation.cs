using TenThousandHours.Services;

namespace TenThousandHours.Questions;

/// <summary>
/// Turns a category's running counter (its "turn") into a question: the groups rotate equally, then the kinds
/// within a group, and each kind walks its shuffled pool. An item is therefore not the subject of a kind again
/// before the rest of that pool has been used.
/// </summary>
internal sealed class QuestionRotation
{
    // Only questions from the same hour are refused, so one subject more than that always has a new one.
    private const int MaxAttemptsPerKind = RoundExporter.RoundsPerHour + 1;

    private readonly IReadOnlyList<QuestionGroup> _groups;

    public QuestionRotation(IQuestionSource source, QuestionCatalog catalog)
    {
        _groups = source.CreateGroups(catalog)
            .Select(group => group with { Kinds = group.Kinds.Where(kind => kind.PoolSize > 0).ToArray() })
            .Where(group => group.Kinds.Count > 0)
            .ToArray();
    }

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
        // Each group starts at another kind, so neighbouring turns differ in kind too.
        var kindIndex = (int)((groupTurn + groupIndex) % kinds.Count);
        var step = groupTurn / kinds.Count;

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
        // Kinds often share their subjects. Spread over the pool, they do not ask about the same item in a row.
        var start = (long)kind.PoolSize * kindIndex / kinds.Count;
        var attempts = Math.Min(kind.PoolSize, MaxAttemptsPerKind);
        for (var attempt = firstAttempt; attempt <= attempts; attempt++)
        {
            var jump = attempt == 0 ? 0 : kind.PoolSize / 2 + attempt;
            var question = kind.Ask((int)((start + step + jump) % kind.PoolSize), random);
            if (question is not null && accept(question))
            {
                return question;
            }
        }

        return null;
    }
}
