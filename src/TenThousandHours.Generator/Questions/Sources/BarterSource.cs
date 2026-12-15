using System.Globalization;

namespace TenThousandHours.Questions.Sources;

/// <summary>
/// Trader barters (T51), one group per trader so that Mechanic (the most barters) does not take over. Two kinds:
/// <c>barter-gives</c> shows what you hand over (as a recipe) and asks what you get; <c>barter-costs</c> shows the
/// item and asks which recipe the trader wants for it. The loyalty level is never shown.
/// <para>
/// What a question may use: a barter that is <see cref="QuizBarter.Usable"/>, has no dogtags, only whole counts, one
/// offered item (a stack of 20 is not a question about "an item") and at most
/// <see cref="QuizQuestionGenerator.MaxRecipeParts"/> different inputs. Barters that are the same except for the
/// loyalty level, or the same feed entry twice, count once. Ref's barters are never loaded (the catalog drops them).
/// </para>
/// <para>
/// Ambiguity is judged on <b>every</b> barter of the feed, also the ones no question uses, so a barter that is left
/// out can never make a right answer wrong.
/// </para>
/// </summary>
internal sealed class BarterSource : IQuestionSource
{
    /// <summary>A longer recipe text does not fit an answer button.</summary>
    internal const int MaxCostLabelLength = 60;

    /// <summary>Recipes with more different inputs than this are not asked as "what is the barter for this".</summary>
    internal const int MaxCostInputKinds = 2;

    public string Category => "barters";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog)
    {
        var index = new BarterIndex(catalog);
        return index.Subjects
            .GroupBy(entry => entry.Barter.Trader)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var gives = group.Where(index.GivesOneItem).ToArray();
                var costs = group.Where(index.HasOneRecipe).ToArray();
                return new QuestionGroup(
                    group.Key,
                    [
                        QuestionKind.Create(
                            $"{group.Key}: barter-gives",
                            gives,
                            entry => $"{entry.Barter.Trader}:{entry.InputKey}",
                            (entry, random) => CreateGives(index, entry, random)),
                        QuestionKind.Create(
                            $"{group.Key}: barter-costs",
                            costs,
                            entry => $"{entry.Barter.Trader}:{entry.Offer.PageId}",
                            (entry, random) => CreateCosts(index, entry, random),
                            entry => entry.Offer)
                    ]);
            })
            .ToArray();
    }

    // ---- barter-gives ---------------------------------------------------------------------------------------------

    private static GeneratedQuizQuestion? CreateGives(BarterIndex index, BarterEntry subject, Random random)
    {
        var correct = subject.Offer;
        var sameInputs = index.OffersWithInputs(subject.InputKey);
        var candidates = index.OffersOf(subject.Barter.Trader)
            .Where(item => item.PageId != correct.PageId
                && !sameInputs.Contains(item.PageId.ToString(CultureInfo.InvariantCulture))
                // An input as a wrong answer, or one named like an input, is no real choice.
                && !subject.Inputs.Any(input => BarterIndex.Overlaps(input.Item, item)))
            .ToList();
        QuestionAnswers.Shuffle(candidates, random);
        // The same wiki type first: a trap that looks like the right answer.
        var ordered = candidates
            .Where(item => item.Type == correct.Type)
            .Concat(candidates.Where(item => item.Type != correct.Type))
            .ToArray();
        var others = AnswerPicker.Fill([correct], [ordered, ordered, ordered], item => item);
        if (others is null)
        {
            return null;
        }

        var answers = others
            .Select(item => new AnswerOption(new QuizAnswerOption(item.Name, item.ImagePageId), false))
            .Append(new AnswerOption(new QuizAnswerOption(correct.Name, correct.ImagePageId), true))
            .ToList();
        return QuestionAnswers.Create($"What can you barter for these at {subject.Barter.Trader}?", answers, random) with
        {
            Recipe = subject.Parts
        };
    }

    // ---- barter-costs ---------------------------------------------------------------------------------------------

    private static GeneratedQuizQuestion? CreateCosts(BarterIndex index, BarterEntry subject, Random random)
    {
        var trader = subject.Barter.Trader;
        var correct = subject.Inputs;
        var correctLabel = subject.RecipeText;
        var real = index.RecipesOf(trader, subject.Offer.PageId);

        // Another real barter of another item at this trader, with as many input kinds and none of the right
        // recipe's items. It gets a count-changed twin like the right recipe does: two pairs of answers, so the
        // right answer is not the only one that repeats an item.
        var wrong = index.CostCandidates(trader)
            .Where(entry => entry.Inputs.Count == correct.Count
                && entry.Offer.VariantKey != subject.Offer.VariantKey
                && !real.Contains(entry.InputKey)
                && entry.RecipeText != correctLabel
                && !entry.Inputs.Any(input => correct.Any(own => own.Item.PageId == input.Item.PageId)))
            .DistinctBy(entry => entry.RecipeText)
            .ToList();
        QuestionAnswers.Shuffle(wrong, random);

        // The right recipe with one count changed. It must be no recipe of this item at this trader.
        var taken = new HashSet<string>(StringComparer.Ordinal) { correctLabel };
        var changed = ChangeOneCount(correct, real, taken, random);
        if (changed is null)
        {
            return null;
        }

        taken.Add(RecipeLabel(changed));
        BarterEntry? other = null;
        List<(QuizItem Item, int Count)>? otherChanged = null;
        foreach (var candidate in wrong)
        {
            if (taken.Contains(candidate.RecipeText))
            {
                continue;
            }

            // Its twin is no real recipe of the right item, nor of the item it is built from.
            var forbidden = index.RecipesOf(trader, candidate.Offer.PageId).Concat(real).ToHashSet(StringComparer.Ordinal);
            var twinTaken = taken.Append(candidate.RecipeText).ToHashSet(StringComparer.Ordinal);
            otherChanged = ChangeOneCount(candidate.Inputs, forbidden, twinTaken, random);
            if (otherChanged is not null)
            {
                other = candidate;
                break;
            }
        }

        if (other is null || otherChanged is null)
        {
            return null;
        }

        var recipes = new List<(string Label, IReadOnlyList<(QuizItem Item, int Count)> Inputs, bool IsCorrect)>
        {
            (correctLabel, correct, true),
            (RecipeLabel(changed), changed, false),
            (other.RecipeText, other.Inputs, false),
            (RecipeLabel(otherChanged), otherChanged, false)
        };
        var answers = recipes
            .Select(recipe => new AnswerOption(
                // One input kind: that item's picture. With more, no picture (all four answers have as many kinds).
                new QuizAnswerOption(recipe.Label, recipe.Inputs.Count == 1 ? recipe.Inputs[0].Item.ImagePageId : null),
                recipe.IsCorrect))
            .ToList();
        return QuestionAnswers.AboutItem(
            $"What is the barter for this at {trader}?",
            subject.Offer,
            ItemNames.GetDisplayName(subject.Offer.Name, subject.Offer.ShortName, null),
            answers,
            random);
    }

    /// <summary>
    /// The recipe with one input's count changed (one more, one less, or double). Null when every change is a real
    /// recipe of the item (or too long, or the same text as another answer).
    /// </summary>
    internal static List<(QuizItem Item, int Count)>? ChangeOneCount(
        IReadOnlyList<(QuizItem Item, int Count)> recipe,
        IReadOnlySet<string> real,
        IReadOnlySet<string> takenLabels,
        Random random)
    {
        var positions = Enumerable.Range(0, recipe.Count).ToList();
        QuestionAnswers.Shuffle(positions, random);
        foreach (var position in positions)
        {
            var counts = new List<int> { recipe[position].Count + 1, recipe[position].Count - 1, recipe[position].Count * 2 };
            QuestionAnswers.Shuffle(counts, random);
            foreach (var count in counts.Where(count => count >= 1 && count != recipe[position].Count))
            {
                var changed = recipe.ToList();
                changed[position] = (recipe[position].Item, count);
                var label = RecipeLabel(changed);
                if (label.Length <= MaxCostLabelLength
                    && !real.Contains(BarterIndex.KeyOf(changed))
                    && !takenLabels.Contains(label))
                {
                    return changed;
                }
            }
        }

        return null;
    }

    /// <summary>"2x Broken LCD" or "2x Broken LCD + 1x Wires".</summary>
    internal static string RecipeLabel(IEnumerable<(QuizItem Item, int Count)> inputs) =>
        string.Join(" + ", inputs.Select(input => $"{input.Count.ToString(CultureInfo.InvariantCulture)}x {input.Item.Name}"));
}

/// <summary>One barter ready for questions: the catalog items of its inputs and offer, and its recipe as text.</summary>
internal sealed record BarterEntry(
    QuizBarter Barter,
    IReadOnlyList<(QuizItem Item, int Count)> Inputs,
    QuizItem Offer,
    string InputKey)
{
    public string RecipeText { get; } = BarterSource.RecipeLabel(Inputs);

    /// <summary>The recipe as shown with a question, in feed order.</summary>
    public IReadOnlyList<RecipePart> Parts { get; } =
        Inputs.Select(input => new RecipePart(input.Item.Name, input.Count, input.Item.ImagePageId, false)).ToArray();
}

/// <summary>What the barter questions look things up in. Built once per catalog.</summary>
internal sealed class BarterIndex
{
    private readonly IReadOnlyList<QuizBarter> _all;
    private readonly Dictionary<long, QuizItem> _items;

    /// <summary>Input recipe of a barter (the same text for the same inputs) to who gives what, over every barter.</summary>
    private readonly ILookup<(string Trader, string InputKey), string> _offersByTraderAndInputs;
    private readonly ILookup<string, string> _offersByInputs;
    private readonly ILookup<(string Trader, string Offer), string> _recipesByTraderAndOffer;
    private readonly HashSet<(string Trader, long Page)> _ambiguousPresets;

    public BarterIndex(QuestionCatalog catalog)
    {
        _items = catalog.Items.ToDictionary(item => item.PageId);

        // The same barter twice (also at two loyalty levels) is one barter: the question never shows the level.
        _all = catalog.Barters.DistinctBy(ExactKey).ToArray();
        _offersByTraderAndInputs = _all.ToLookup(
            barter => (barter.Trader, InputKeyOf(barter)), barter => IdentityOf(barter.Offer));
        _offersByInputs = _all.ToLookup(InputKeyOf, barter => IdentityOf(barter.Offer));
        _recipesByTraderAndOffer = _all.ToLookup(
            barter => (barter.Trader, IdentityOf(barter.Offer)), barter => InputKeyOf(barter));
        _ambiguousPresets = _all
            .Where(barter => barter.Offer.IsPreset && barter.Offer.PageId is not null)
            .GroupBy(barter => (barter.Trader, Page: barter.Offer.PageId!.Value))
            .Where(group => group.Select(barter => barter.Offer.FeedItemId).Distinct().Count() >= 2)
            .Select(group => group.Key)
            .ToHashSet();
        Subjects = _all.Select(Prepare).OfType<BarterEntry>().ToArray();
    }

    /// <summary>The barters the questions are about.</summary>
    public IReadOnlyList<BarterEntry> Subjects { get; }

    /// <summary>The inputs give one item only at this trader, and nothing is unclear about which.</summary>
    public bool GivesOneItem(BarterEntry entry) =>
        _offersByTraderAndInputs[(entry.Barter.Trader, entry.InputKey)].Distinct().Count() == 1
        && !Leaks(entry);

    /// <summary>The trader has one recipe for the offered item, and the offer does not give itself away.</summary>
    public bool HasOneRecipe(BarterEntry entry) =>
        entry.Inputs.Count <= BarterSource.MaxCostInputKinds
        && entry.RecipeText.Length <= BarterSource.MaxCostLabelLength
        && RecipesOf(entry.Barter.Trader, entry.Offer.PageId).Count == 1
        && !Leaks(entry);

    /// <summary>The offered item's name contains an input's name, or the other way round, or they are colour variants.</summary>
    private static bool Leaks(BarterEntry entry) => entry.Inputs.Any(input => Overlaps(input.Item, entry.Offer));

    /// <summary>One name contains the other, or the two are colour variants of one item.</summary>
    internal static bool Overlaps(QuizItem left, QuizItem right) =>
        left.VariantKey == right.VariantKey
        || left.Name.Contains(right.Name, StringComparison.OrdinalIgnoreCase)
        || right.Name.Contains(left.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>The ids of the items that barters with these inputs give, at any trader.</summary>
    public IReadOnlySet<string> OffersWithInputs(string inputKey) => _offersByInputs[inputKey].ToHashSet();

    /// <summary>The recipes (as input keys) that the trader has for the item, in the whole feed.</summary>
    public IReadOnlySet<string> RecipesOf(string trader, long offerPage) =>
        _recipesByTraderAndOffer[(trader, offerPage.ToString(CultureInfo.InvariantCulture))].ToHashSet();

    /// <summary>The items the trader offers in barters, for wrong answers. Not the ones that cannot be shown.</summary>
    public IEnumerable<QuizItem> OffersOf(string trader) =>
        _all
            .Where(barter => barter.Trader == trader && barter.Usable && barter.Items.All(item => item.MinLevel is null))
            .Select(barter => _items.GetValueOrDefault(barter.Offer.PageId ?? -1))
            .OfType<QuizItem>()
            .DistinctBy(item => item.PageId);

    /// <summary>The barters of the trader that can be shown as a recipe, one per recipe text and offered item.</summary>
    public IEnumerable<BarterEntry> CostCandidates(string trader) =>
        Subjects.Where(entry => entry.Barter.Trader == trader
            && entry.Inputs.Count <= BarterSource.MaxCostInputKinds
            && entry.RecipeText.Length <= BarterSource.MaxCostLabelLength
            && RecipesOf(trader, entry.Offer.PageId).Count == 1);

    private BarterEntry? Prepare(QuizBarter barter)
    {
        if (!barter.Usable
            || barter.Items.Count is 0 or > QuizQuestionGenerator.MaxRecipeParts
            || barter.Items.Any(item => item.MinLevel is not null || item.PageId is null || !IsWhole(item.Count))
            || barter.Offer.PageId is not { } offerPage
            || barter.Offer.Count != 1
            || barter.Items.Select(item => item.PageId).Distinct().Count() != barter.Items.Count
            || !_items.TryGetValue(offerPage, out var offer)
            || (barter.Offer.IsPreset && _ambiguousPresets.Contains((barter.Trader, offerPage))))
        {
            return null;
        }

        var inputs = new List<(QuizItem Item, int Count)>();
        foreach (var item in barter.Items)
        {
            if (!_items.TryGetValue(item.PageId!.Value, out var found))
            {
                return null;
            }

            inputs.Add((found, (int)item.Count));
        }

        return new BarterEntry(barter, inputs, offer, KeyOf(inputs));
    }

    private static bool IsWhole(double value) => value >= 1 && value == Math.Floor(value);

    /// <summary>The identity of an item that is told apart from others: its page (a preset is its base weapon), else the feed id.</summary>
    private static string IdentityOf(RecipeItem item) =>
        item.PageId?.ToString(CultureInfo.InvariantCulture) ?? $"feed:{item.FeedItemId}";

    private static string ExactKey(QuizBarter barter) =>
        $"{barter.Trader}|{string.Join(',', barter.Items.Select(ExactItemKey).Order(StringComparer.Ordinal))}|{ExactItemKey(barter.Offer)}";

    private static string ExactItemKey(RecipeItem item) =>
        $"{item.FeedItemId}x{item.Count.ToString(CultureInfo.InvariantCulture)}m{item.MinLevel}";

    /// <summary>The inputs of a barter as one text (page and count, sorted), for every barter of the feed.</summary>
    private static string InputKeyOf(QuizBarter barter) =>
        string.Join(
            ',',
            barter.Items
                .Select(item => $"{IdentityOf(item)}x{item.Count.ToString(CultureInfo.InvariantCulture)}m{item.MinLevel}")
                .Order(StringComparer.Ordinal));

    /// <summary>The same text for a recipe of catalog items (it matches <see cref="InputKeyOf"/> for barters without dogtags).</summary>
    internal static string KeyOf(IEnumerable<(QuizItem Item, int Count)> inputs) =>
        string.Join(
            ',',
            inputs
                .Select(input => $"{input.Item.PageId.ToString(CultureInfo.InvariantCulture)}x{input.Count.ToString(CultureInfo.InvariantCulture)}m")
                .Order(StringComparer.Ordinal));
}
