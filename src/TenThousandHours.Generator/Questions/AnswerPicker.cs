using TenThousandHours.Data;

namespace TenThousandHours.Questions;

/// <summary>
/// Picks the other items of a question that has four items as answers (T25): at least two that players know and at most
/// one obscure one, and never two colour variants of one item. When a pool cannot give that, the rule is relaxed one
/// step at a time (<see cref="Mixes"/>), so a small pool still gets its question.
/// </summary>
internal static class AnswerPicker
{
    /// <summary>What four answers must hold.</summary>
    internal readonly record struct Mix(int MinKnown, int MaxObscure);

    /// <summary>
    /// The rule and how it is relaxed. First fewer known items, then more obscure ones: four familiar items are a
    /// better question than one known and two nobody has seen. Four obscure ones only when there is nothing else.
    /// </summary>
    internal static readonly Mix[] Mixes =
    [
        new(2, 1),
        new(1, 1),
        new(0, 1),
        new(1, 2),
        new(0, 2),
        new(0, 3),
        new(0, 4)
    ];

    /// <summary>
    /// Leaves out the pools that can only give questions with two or more obscure items (the pistol slides of one trader),
    /// as long as another pool of the same kind can do better.
    /// </summary>
    /// <param name="pools">The pools a kind takes its subjects from; one question stays inside one pool.</param>
    /// <param name="item">The item of an answer.</param>
    /// <param name="value">What must differ between the answers; null when nothing has to.</param>
    public static TPool[] WithoutObscurePools<TPool, T>(
        IEnumerable<TPool> pools,
        Func<T, QuizItem> item,
        Func<T, double>? value = null)
        where TPool : IEnumerable<T>
    {
        var all = pools.ToArray();
        var good = all
            .Where(pool =>
            {
                var recognizable = pool.Where(option => item(option).Tier != PopularityTier.Obscure).ToArray();
                return recognizable.Select(option => item(option).VariantKey).Distinct().Count() >= 3
                    && (value is null || recognizable.Select(value).Distinct().Count() >= 3);
            })
            .ToArray();
        return good.Length > 0 ? good : all;
    }

    /// <summary>
    /// The items for the open places, or null when the places cannot be filled at all. Each place has its own
    /// candidates; the first that fit win, so put them in the wanted (or a shuffled) order. Places that share
    /// candidates must pass the same list object.
    /// </summary>
    /// <param name="given">The answers that are already decided.</param>
    /// <param name="places">The candidates for each open place.</param>
    /// <param name="item">The item of an answer.</param>
    public static T[]? Fill<T>(
        IReadOnlyCollection<T> given,
        IReadOnlyList<IReadOnlyList<T>> places,
        Func<T, QuizItem> item) =>
        Mixes.Select(mix => Fill(given, places, item, mix)).FirstOrDefault(picked => picked is not null);

    /// <summary>The same for one mix only, with an extra condition between every two answers.</summary>
    internal static T[]? Fill<T>(
        IReadOnlyCollection<T> given,
        IReadOnlyList<IReadOnlyList<T>> places,
        Func<T, QuizItem> item,
        Mix mix,
        Func<T, T, bool>? fitsWith = null)
    {
        var answers = given.ToList();
        var givenKnown = given.Count(answer => item(answer).Tier == PopularityTier.Known);
        var givenObscure = given.Count(answer => item(answer).Tier == PopularityTier.Obscure);

        // Without enough known items (a catalog that was never judged has none) there is nothing to search.
        var candidateTiers = places.Distinct().SelectMany(candidates => candidates).Select(candidate => item(candidate).Tier).ToArray();
        if (givenKnown + candidateTiers.Count(tier => tier == PopularityTier.Known) < mix.MinKnown
            || givenObscure + places.Count - candidateTiers.Count(tier => tier != PopularityTier.Obscure) > mix.MaxObscure)
        {
            return null;
        }

        return FillFrom(0, 0, givenKnown, givenObscure) ? answers.Skip(given.Count).ToArray() : null;

        // Tries every combination, so the mix is relaxed only when it is really impossible.
        bool FillFrom(int place, int start, int known, int obscure)
        {
            if (place == places.Count)
            {
                return true;
            }

            var candidates = places[place];
            var openAfter = places.Count - place - 1;
            for (var index = start; index < candidates.Count; index++)
            {
                var candidate = candidates[index];
                var tier = item(candidate).Tier;
                var knownNow = known + (tier == PopularityTier.Known ? 1 : 0);
                var obscureNow = obscure + (tier == PopularityTier.Obscure ? 1 : 0);
                if (knownNow + openAfter < mix.MinKnown
                    || obscureNow > mix.MaxObscure
                    || !answers.All(other => CanMeet(other, candidate)))
                {
                    continue;
                }

                answers.Add(candidate);
                // The order of places with the same candidates does not matter: do not try a combination twice.
                var sameCandidates = openAfter > 0 && ReferenceEquals(places[place + 1], candidates);
                if (FillFrom(place + 1, sameCandidates ? index + 1 : 0, knownNow, obscureNow))
                {
                    return true;
                }

                answers.RemoveAt(answers.Count - 1);
            }

            return false;
        }

        bool CanMeet(T other, T candidate) =>
            item(other).VariantKey != item(candidate).VariantKey
            && (fitsWith is null || fitsWith(other, candidate));
    }
}
