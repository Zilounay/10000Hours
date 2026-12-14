using System.Text;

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
    private readonly Func<int, Random, GeneratedQuizQuestion?> _ask;

    private QuestionKind(string name, int poolSize, Func<int, Random, GeneratedQuizQuestion?> ask)
    {
        Name = name;
        PoolSize = poolSize;
        _ask = ask;
    }

    public string Name { get; }

    public int PoolSize { get; }

    /// <param name="name">For tests and debugging.</param>
    /// <param name="pool">Everything this kind can ask about. Filter out here what can never be asked.</param>
    /// <param name="key">A stable, unique key per subject, such as the page id.</param>
    /// <param name="ask">Makes the question. It may only use the subject and the given random numbers.</param>
    public static QuestionKind Create<T>(
        string name,
        IEnumerable<T> pool,
        Func<T, string> key,
        Func<T, Random, GeneratedQuizQuestion?> ask)
    {
        var subjects = pool
            .Select(subject => (Subject: subject, Key: key(subject)))
            .OrderBy(entry => Hash(entry.Key))
            .ThenBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => entry.Subject)
            .ToArray();
        return new QuestionKind(name, subjects.Length, (index, random) => ask(subjects[index], random));
    }

    internal GeneratedQuizQuestion? Ask(int index, Random random) => _ask(index, random);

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
