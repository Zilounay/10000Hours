namespace TenThousandHours.Questions;

/// <summary>
/// The questions of the supplies category that are not "a number of an item" (<see cref="StatQuestions"/>): yes or no
/// properties and what an injector does. Every one of them has exactly one right answer: the other three are checked
/// against the same property.
/// </summary>
internal static class SupplyKinds
{
    private sealed record Choice(QuizItem Item);

    /// <summary>
    /// "Which {noun} can stop a heavy bleed?" (or "cannot"): one item whose property is <paramref name="askFor"/> and
    /// three whose property is the opposite. Needs three of the opposite kind in the pool, or the subject is skipped.
    /// </summary>
    /// <param name="has">The property, from the item's own data.</param>
    /// <param name="askFor">True: the right answer has it. False: the right answer lacks it.</param>
    /// <param name="detail">What the reveal says about each answer.</param>
    public static QuestionKind CreateFlag(
        string name,
        IReadOnlyCollection<QuizItem> pool,
        Func<QuizItem, bool?> has,
        bool askFor,
        string question,
        Func<QuizItem, string> detail)
    {
        var known = pool.Where(item => has(item) is not null).ToArray();
        var others = known.Where(item => has(item) != askFor).ToArray();
        return QuestionKind.Create(
            name,
            others.Length < 3 ? Enumerable.Empty<QuizItem>() : known.Where(item => has(item) == askFor),
            item => item.Key,
            (subject, random) =>
            {
                var candidates = others.ToList();
                QuestionAnswers.Shuffle(candidates, random);
                if (AnswerPicker.Fill([subject], [candidates, candidates, candidates], item => item) is not { } wrong)
                {
                    return null;
                }

                var options = wrong.Prepend(subject).Select(item => new Choice(item)).ToArray();
                var right = options[0];
                return QuestionAnswers.BetweenItems(
                    question, options, right, choice => choice.Item, choice => detail(choice.Item), random);
            });
    }

    /// <summary>
    /// "What does this bandage treat?": the right answer is what the item cures, the wrong ones are what other items
    /// cure and that has nothing in common with it (a surgical kit that also fixes fractures is no wrong answer
    /// for a splint). An item whose name says it (a splint fixes fractures) is not asked.
    /// </summary>
    public static QuestionKind CreateTreats(
        string name,
        IReadOnlyCollection<QuizItem> pool,
        Func<QuizItem, bool> nameGivesItAway,
        Func<QuizItem, string> noun)
    {
        var sets = pool
            .Select(item => (Item: item, Cures: Relevant(item)))
            .Where(pair => pair.Cures.Count > 0)
            .ToArray();
        return QuestionKind.Create(
            name,
            sets.Where(pair => !nameGivesItAway(pair.Item)).Select(pair => pair.Item),
            item => item.Key,
            (subject, random) =>
            {
                var cures = Relevant(subject);
                var wrong = sets
                    .Where(pair => !pair.Cures.Overlaps(cures))
                    .Select(pair => SupplyStats.DescribeCures(Order(pair.Cures)))
                    .Distinct()
                    .ToList();
                if (wrong.Count < 3)
                {
                    return null;
                }

                QuestionAnswers.Shuffle(wrong, random);
                var answers = wrong
                    .Take(3)
                    .Select(label => new AnswerOption(new QuizAnswerOption(Capitalize(label)), false))
                    .Append(new AnswerOption(new QuizAnswerOption(Capitalize(SupplyStats.DescribeCures(Order(cures)))), true))
                    .ToList();
                return QuestionAnswers.AboutItem(
                    $"What does this {noun(subject)} treat?",
                    subject,
                    ItemNames.GetDisplayName(subject.Name, subject.ShortName, null),
                    answers,
                    random);
            },
            item => item);
    }

    private static HashSet<string> Relevant(QuizItem item) =>
        (SupplyStats.ReadCures(item) ?? new HashSet<string>())
            .Where(cure => cure is SupplyStats.LightBleeding or SupplyStats.HeavyBleeding
                or SupplyStats.Fracture or SupplyStats.LostLimb)
            .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> Order(IEnumerable<string> cures) =>
        cures.OrderBy(cure => Array.IndexOf(
            [SupplyStats.LightBleeding, SupplyStats.HeavyBleeding, SupplyStats.Fracture, SupplyStats.LostLimb], cure));

    private static string Capitalize(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    private sealed record EffectSubject(Injector Injector, StimEffect Effect);

    /// <summary>"Which injector boosts your Endurance skill?": the other three have nothing of that family at all.</summary>
    public static QuestionKind CreateWhichInjector(IReadOnlyList<Injector> injectors)
    {
        var subjects = injectors
            .Where(Askable)
            .SelectMany(injector => injector.Benefits.Where(effect => effect.Phrase is not null)
                .Select(effect => new EffectSubject(injector, effect)))
            .Where(subject => Others(injectors, subject.Effect.Family).Count() >= 3)
            .ToArray();
        return QuestionKind.Create(
            "injectors: which gives this effect",
            subjects,
            subject => subject.Injector.Item.Key + ":" + subject.Effect.Family,
            (subject, random) =>
            {
                var candidates = Others(injectors, subject.Effect.Family).ToList();
                QuestionAnswers.Shuffle(candidates, random);
                if (AnswerPicker.Fill(
                    [subject.Injector], [candidates, candidates, candidates], injector => injector.Item) is not { } wrong)
                {
                    return null;
                }

                var options = wrong.Prepend(subject.Injector).ToArray();
                return QuestionAnswers.BetweenItems(
                    $"Which injector {subject.Effect.Phrase}?",
                    options,
                    subject.Injector,
                    injector => injector.Item,
                    injector => Summary(injector, subject.Effect.Family),
                    random);
            });
    }

    /// <summary>
    /// "What does this injector do?" (benefits) or "What is a downside of this injector?" (side effects): the wrong
    /// answers are effects of other injectors of a family that this injector does not have in any form.
    /// </summary>
    public static QuestionKind CreateWhatItDoes(IReadOnlyList<Injector> injectors, bool sideEffects)
    {
        IEnumerable<StimEffect> Of(Injector injector) => sideEffects ? injector.SideEffects : injector.Benefits;
        var subjects = injectors.Where(Askable).Where(injector => Of(injector).Any()).ToArray();
        return QuestionKind.Create(
            sideEffects ? "injectors: downside" : "injectors: what it does",
            subjects,
            injector => injector.Item.Key,
            (injector, random) =>
            {
                var right = Of(injector).ToList();
                QuestionAnswers.Shuffle(right, random);
                var candidates = injectors
                    .Where(other => other != injector && !other.HasRandomEffects)
                    .SelectMany(other => Of(other).Select(effect => (Other: other, Effect: effect)))
                    .Where(pair => !injector.Families.Contains(pair.Effect.Family))
                    .ToList();
                QuestionAnswers.Shuffle(candidates, random);
                var picked = new List<(Injector Other, StimEffect Effect)>();
                foreach (var candidate in candidates)
                {
                    // Three different families, so no two wrong answers are the same kind of effect.
                    if (picked.All(other => other.Effect.Family != candidate.Effect.Family))
                    {
                        picked.Add(candidate);
                    }

                    if (picked.Count == 3)
                    {
                        break;
                    }
                }

                if (picked.Count < 3)
                {
                    return null;
                }

                var answers = picked
                    .Select(pair => new AnswerOption(new QuizAnswerOption(pair.Effect.Text!, null, DisplayName(pair.Other)), false))
                    .Append(new AnswerOption(new QuizAnswerOption(right[0].Text!), true))
                    .ToList();
                return QuestionAnswers.AboutItem(
                    sideEffects ? "What is a downside of this injector?" : "What does this injector do?",
                    injector.Item,
                    DisplayName(injector),
                    answers,
                    random);
            },
            injector => injector.Item);
    }

    /// <summary>The injectors with nothing of this family (the chance-based cocktails are never offered).</summary>
    private static IEnumerable<Injector> Others(IReadOnlyList<Injector> injectors, string family) =>
        injectors.Where(other => !other.HasRandomEffects && !other.Families.Contains(family));

    /// <summary>An injector with several effects, no chance-based ones (the cocktails), and a list from the feed.</summary>
    private static bool Askable(Injector injector) => injector.HasStimEffects && !injector.HasRandomEffects;

    private static string Summary(Injector injector, string family)
    {
        var shown = injector.Benefits.ToList();
        var matching = shown.FirstOrDefault(effect => effect.Family == family);
        var rest = shown.Where(effect => effect != matching).Take(matching is null ? 2 : 1);
        var parts = (matching is null ? [] : new[] { matching }).Concat(rest).Select(effect => effect.Text!).ToArray();
        return parts.Length == 0 ? "No clear benefit" : string.Join("; ", parts);
    }

    /// <summary>The tile's short name ("Zagustin") when there is one: the full name says "hemostatic drug injector".</summary>
    internal static string DisplayName(Injector injector) => DisplayName(injector.Item);

    internal static string DisplayName(QuizItem item) =>
        !string.IsNullOrWhiteSpace(item.FeedShortName)
            ? ItemNames.CollapseSpaces(item.FeedShortName)
            : ItemNames.GetDisplayName(item.Name, item.ShortName, null);
}
