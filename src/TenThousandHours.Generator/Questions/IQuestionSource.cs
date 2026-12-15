using System.Text;
using TenThousandHours.Data;

namespace TenThousandHours.Questions;

/// <summary>
/// The questions of one category. To add one: implement this, and list it in <see cref="QuestionSources"/>.
/// A source only says what can be asked; <see cref="QuestionRotation"/> decides what is asked when.
/// </summary>
public interface IQuestionSource
{
    /// <summary>The key used in <c>Questions:Weights</c>; one of <see cref="QuestionWeights.Categories"/>.</summary>
    string Category { get; }

    /// <summary>The groups take turns, and so do the kinds inside a group. Empty ones are skipped.</summary>
    IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog);
}

public sealed record QuestionGroup(string Name, IReadOnlyList<QuestionKind> Kinds);

/// <summary>
/// One way of asking, with the pool of subjects it can ask about. The pool is kept in a fixed shuffled order.
/// The order depends only on the subjects' keys, so kinds that share subjects walk them in the same order.
/// </summary>
public sealed class QuestionKind
{
    private readonly PoolWalk _walk;
    private readonly Func<int, Random, GeneratedQuizQuestion?> _ask;

    private QuestionKind(string name, PoolWalk walk, Func<int, Random, GeneratedQuizQuestion?> ask)
    {
        Name = name;
        _walk = walk;
        _ask = ask;
    }

    public string Name { get; }

    /// <summary>How many turns this kind gets per round of its group, relative to the others (default 1).</summary>
    public int Weight { get; private init; } = 1;

    /// <summary>The same kind with more turns in its group: a small pool should not come back as often as a big one.</summary>
    public QuestionKind WithWeight(int weight) =>
        weight < 1 ? throw new ArgumentOutOfRangeException(nameof(weight)) : new QuestionKind(Name, _walk, _ask) { Weight = weight };

    public int PoolSize => _walk.Size;

    /// <param name="name">For tests and debugging.</param>
    /// <param name="pool">Everything this kind can ask about. Filter out here what can never be asked.</param>
    /// <param name="key">A stable, unique key per subject, such as the page id.</param>
    /// <param name="ask">Makes the question. It may only use the subject and the given random numbers.</param>
    /// <param name="aboutItem">
    /// For a question about one item: that item. Obscure ones then come up rarely (see <see cref="PoolWalk"/>). Leave it
    /// out when the answers are the items: <see cref="AnswerPicker"/> puts known ones next to an obscure subject.
    /// </param>
    public static QuestionKind Create<T>(
        string name,
        IEnumerable<T> pool,
        Func<T, string> key,
        Func<T, Random, GeneratedQuizQuestion?> ask,
        Func<T, QuizItem>? aboutItem = null)
    {
        var subjects = pool
            .Select(subject => (Subject: subject, Key: key(subject)))
            .OrderBy(entry => Hash(entry.Key))
            .ThenBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => entry.Subject)
            .ToArray();
        var obscure = aboutItem is null ? [] : subjects.Where(subject => aboutItem(subject).Tier == PopularityTier.Obscure).ToArray();
        var walk = new PoolWalk(subjects.Length - obscure.Length, obscure.Length);
        if (!walk.IsPlain)
        {
            // Both parts keep the shuffled order.
            subjects = [.. subjects.Where(subject => aboutItem!(subject).Tier != PopularityTier.Obscure), .. obscure];
        }

        return new QuestionKind(name, walk, (index, random) => ask(subjects[index], random));
    }

    /// <summary>Which subject a turn is about; see <see cref="PoolWalk.SubjectAt"/> for the numbers.</summary>
    internal int SubjectAt(long step, int attempt, int kindIndex, int kindCount) =>
        _walk.SubjectAt(step, attempt, kindIndex, kindCount);

    internal GeneratedQuizQuestion? Ask(int subject, Random random) => _ask(subject, random);

    // FNV-1a with a final mix, so that neighbouring page ids end up far apart. string.GetHashCode differs per run.
    private static ulong Hash(string value)
    {
        unchecked
        {
            var hash = 14695981039346656037UL;
            foreach (var part in Encoding.UTF8.GetBytes(value))
            {
                hash = (hash ^ part) * 1099511628211UL;
            }

            hash = (hash ^ (hash >> 30)) * 0xBF58476D1CE4E5B9UL;
            hash = (hash ^ (hash >> 27)) * 0x94D049BB133111EBUL;
            return hash ^ (hash >> 31);
        }
    }
}
