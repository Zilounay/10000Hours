using System.Globalization;
using System.Text.RegularExpressions;

namespace TenThousandHours.Questions;

/// <summary>
/// A stat that may be asked about, for which item types, and how. Only stats with a rule become a question, so an
/// unknown wiki field never does. In the texts, {0} is the item type.
/// </summary>
/// <param name="StatKey">The stat in the catalog.</param>
/// <param name="Name">How the stat is called in the question and in the detail at the reveal.</param>
/// <param name="Types">The item types to ask about; null for all.</param>
internal sealed record StatRule(string StatKey, string Name, IReadOnlyCollection<string>? Types)
{
    public string Unit { get; init; } = string.Empty;

    /// <summary>Values outside these limits are not asked about and not offered as an answer.</summary>
    public double Min { get; init; } = double.NegativeInfinity;

    public double Max { get; init; } = double.PositiveInfinity;

    /// <summary>The stored value is negative and the question is about its size ("reduces recoil").</summary>
    public bool IsReduction { get; init; }

    /// <summary>How far apart the answers of a value question are at least, as a share of the value.</summary>
    public double AnswerGap { get; init; } = 0.05;

    /// <summary>The same as a number, for a stat that only comes in such steps (0.5 for ergonomics).</summary>
    public double SmallestStep { get; init; }

    /// <summary>The values are rounded to this many decimals.</summary>
    public int Decimals { get; init; } = 4;

    /// <summary>
    /// Where the value comes from when it is not simply the stored stat (the feed value that wins over the wiki).
    /// Null means no value.
    /// </summary>
    public Func<QuizItem, double?>? ValueOf { get; init; }

    /// <summary>Colour variants of an item (see <see cref="ItemVariants"/>) count as one item.</summary>
    public bool MergeVariants { get; init; }

    /// <summary>
    /// A wrong answer of a value question must be a value that another item of the type has (a slot count that
    /// exists), not a plausible number made up. A subject that cannot get three such neighbours is not asked.
    /// </summary>
    public bool OnlyExistingValues { get; init; }

    /// <summary>The short name (and the one on the tile) may not show the value either, not only the name.</summary>
    public bool CheckShortNames { get; init; }

    /// <summary>Items that may not be asked about or offered, whatever their value (a name that shows the answer).</summary>
    public Func<QuizItem, bool>? Include { get; init; }

    /// <summary>
    /// What may be compared with each other and what the wrong answers come from. Default: the item's type.
    /// A rule can pool several types ("painkiller": pills and balms) or use a smaller group.
    /// </summary>
    public Func<QuizItem, string>? PoolOf { get; init; }

    /// <summary>How the question of one item names it ("bandage", "splint"). Default: the noun of its type.</summary>
    public Func<QuizItem, string>? NounOf { get; init; }

    /// <summary>How a comparison names the items it compares, when the pool is not of one type.</summary>
    public string? ComparisonNoun { get; init; }

    /// <summary>The name above the picture, when the plain one gives the answer away or reads badly.</summary>
    public Func<QuizItem, string>? DisplayNameOf { get; init; }

    /// <summary>Positive values are written with a plus: "+5", "-19", "0" (a change, not an amount).</summary>
    public bool Signed { get; init; }

    public string? ValueText { get; init; }

    public string? HighestText { get; init; }

    public string? LowestText { get; init; }

    public string Format(double value) =>
        (Signed && value > 0 ? "+" : string.Empty)
        + value.ToString("0.####", CultureInfo.InvariantCulture)
        + (Unit is "" or "%" ? Unit : " " + Unit);

    public string FormatDetail(double value) =>
        $"{char.ToUpperInvariant(Name[0])}{Name[1..]}: {(IsReduction ? "-" : string.Empty)}{Format(value)}";
}

/// <summary>
/// Questions about a number of an item: "What is the X of this foregrip?" and "Which foregrip has the highest X?".
/// Only items of the same type are compared.
/// </summary>
internal static partial class StatQuestions
{
    // With fewer different values in a type, the answer would (nearly) always be the same.
    private const int MinValuesToAsk = 3;
    private const int MinValuesToCompare = 4;

    private sealed record Entry(QuizItem Item, StatRule Rule, double Value)
    {
        /// <summary>What this entry is compared with.</summary>
        public string PoolKey => Rule.PoolOf?.Invoke(Item) ?? Item.Type;
    }

    /// <summary>
    /// One group of kinds. Each topic is one thing to ask about; give it several rules when it has another name or
    /// stat key for some types. The kinds alternate topics, and value questions with comparisons. A topic that can
    /// only be asked in one of those two ways uses it for both turns, so the topics still come up equally often.
    /// </summary>
    public static QuestionGroup CreateGroup(QuestionCatalog catalog, string name, params StatRule[][] topics)
    {
        var forms = topics
            .Select(rules =>
            {
                var pools = CreatePools(catalog, rules);
                var value = CreateValueKind(rules[0].Name, pools);
                var comparison = CreateComparisonKind(rules[0].Name, pools);
                return new[]
                {
                    value.PoolSize > 0 ? value : comparison,
                    comparison.PoolSize > 0 ? comparison : value
                };
            })
            .ToArray();
        var kinds = new List<QuestionKind>();
        for (var index = 0; index < topics.Length * 2; index++)
        {
            var topic = index % topics.Length;
            kinds.Add(forms[topic][(topic + index / topics.Length) % 2]);
        }

        return new QuestionGroup(name, kinds);
    }

    private static QuestionKind CreateValueKind(string name, Entry[][] pools)
    {
        var usable = pools.Where(pool => CountValues(pool) >= MinValuesToAsk).ToArray();
        var valuesByType = usable.ToDictionary(
            pool => pool[0].PoolKey,
            pool => pool.Select(entry => entry.Value).Distinct().ToArray());
        return QuestionKind.Create(
            $"{name}: value",
            usable.SelectMany(pool => pool),
            entry => entry.Item.Key,
            (entry, random) =>
            {
                var rule = entry.Rule;
                var choices = QuestionAnswers.BuildNumberChoices(
                    entry.Value,
                    valuesByType[entry.PoolKey],
                    rule.Min,
                    rule.Max,
                    rule.AnswerGap,
                    rule.SmallestStep,
                    random,
                    rule.OnlyExistingValues);
                if (rule.OnlyExistingValues && !choices.All(valuesByType[entry.PoolKey].Contains))
                {
                    return null;
                }

                var answers = choices
                    .Select(value => new AnswerOption(new QuizAnswerOption(rule.Format(value)), value == entry.Value))
                    .ToList();
                return answers.Count != 4
                    ? null
                    : QuestionAnswers.AboutItem(
                        GetText(rule.ValueText ?? $"What is the {rule.Name} of this {{0}}?", entry, false),
                        entry.Item,
                        rule.DisplayNameOf?.Invoke(entry.Item)
                            ?? ItemNames.GetDisplayName(entry.Item.Name, entry.Item.ShortName, null),
                        answers,
                        random);
            });
    }

    private static QuestionKind CreateComparisonKind(string name, Entry[][] pools)
    {
        var usable = pools.Where(pool => CountValues(pool) >= MinValuesToCompare).ToArray();
        var poolsByType = usable.ToDictionary(pool => pool[0].PoolKey);
        return QuestionKind.Create(
            $"{name}: compare",
            usable.SelectMany(pool => pool),
            entry => entry.Item.Key,
            (entry, random) =>
            {
                var pool = entry.Rule.MergeVariants
                    ? poolsByType[entry.PoolKey]
                        .Where(other => other == entry
                            || ItemVariants.GetVariantKey(other.Item.Name)
                                != ItemVariants.GetVariantKey(entry.Item.Name))
                        .ToArray()
                    : poolsByType[entry.PoolKey];
                IReadOnlyList<Entry>? options = null;
                // Two variants among the three others: draw again (the random numbers move on).
                for (var attempt = 0; attempt < 8 && options is null; attempt++)
                {
                    options = QuestionAnswers.PickComparison(entry, pool, option => option.Value, random);
                    if (options is not null && entry.Rule.MergeVariants && HasSiblings(options))
                    {
                        options = null;
                    }
                }

                if (options is null)
                {
                    return null;
                }

                var rule = entry.Rule;
                var askHighest = random.Next(2) == 0;
                return QuestionAnswers.BetweenItems(
                    askHighest
                        ? GetText(rule.HighestText ?? $"Which {{0}} has the highest {rule.Name}?", entry, true)
                        : GetText(rule.LowestText ?? $"Which {{0}} has the lowest {rule.Name}?", entry, true),
                    options,
                    askHighest ? options.MaxBy(option => option.Value)! : options.MinBy(option => option.Value)!,
                    option => option.Item,
                    option => option.Rule.FormatDetail(option.Value),
                    random);
            });
    }

    /// <summary>One pool per item type: what may be compared with each other.</summary>
    private static Entry[][] CreatePools(QuestionCatalog catalog, StatRule[] rules) =>
        rules
            .SelectMany(rule => CreateEntries(catalog, rule))
            .GroupBy(entry => entry.PoolKey)
            .Select(group => group.ToArray())
            .ToArray();

    private static IEnumerable<Entry> CreateEntries(QuestionCatalog catalog, StatRule rule)
    {
        var entries = catalog.Items
            .Where(item => (rule.Types is null || rule.Types.Contains(item.Type)) && (rule.Include?.Invoke(item) ?? true))
            .Select(item => (Item: item, Raw: rule.ValueOf is null
                ? item.Numbers.TryGetValue(rule.StatKey, out var stored) ? stored : (double?)null
                : rule.ValueOf(item)))
            .Where(pair => pair.Raw is not null)
            .Select(pair => new Entry(
                pair.Item,
                rule,
                Math.Round(pair.Raw!.Value * (rule.IsReduction ? -1 : 1), rule.Decimals)))
            .Where(entry => entry.Value >= rule.Min
                && entry.Value <= rule.Max
                && !NameShowsValue(entry, rule.CheckShortNames));
        return rule.MergeVariants ? MergeVariants(entries) : entries;
    }

    /// <summary>
    /// One entry per variant key, type and value: the same base name with the same value is one item. A variant
    /// with another value (a plate carrier with other pouches) is an item of its own, but it is never offered in
    /// the same question as its sibling: see <see cref="HasSiblings"/>. The one with a picture and the lowest page
    /// id stands for the merged ones.
    /// </summary>
    private static IEnumerable<Entry> MergeVariants(IEnumerable<Entry> entries) =>
        entries
            .GroupBy(entry => (entry.Item.Type, Key: ItemVariants.GetVariantKey(entry.Item.Name), entry.Value))
            .Select(group => group
                .OrderByDescending(entry => entry.Item.HasImage)
                .ThenBy(entry => entry.Item.PageId)
                .First());

    private static bool HasSiblings(IEnumerable<Entry> options) =>
        options.Select(option => ItemVariants.GetVariantKey(option.Item.Name)).Distinct().Count()
        < options.Count();

    private static int CountValues(Entry[] pool) => pool.Select(entry => entry.Value).Distinct().Count();

    private static string GetText(string text, Entry entry, bool comparison) =>
        string.Format(
            CultureInfo.InvariantCulture,
            text,
            comparison
                ? entry.Rule.ComparisonNoun ?? ItemTypes.GetNoun(entry.Item.Type)
                : entry.Rule.NounOf?.Invoke(entry.Item) ?? ItemTypes.GetNoun(entry.Item.Type));

    /// <summary>"AK-74 5.45x39 30-round magazine" gives away a capacity of 30. Calibers do not count.</summary>
    private static bool NameShowsValue(Entry entry, bool alsoShortNames)
    {
        var value = Math.Abs(entry.Value).ToString("0.####", CultureInfo.InvariantCulture);
        var names = alsoShortNames
            ? new[] { entry.Item.Name, entry.Item.ShortName, entry.Item.FeedShortName }
            : [entry.Item.Name];
        return names.Any(name => name is not null
            && NumberInNameRegex().Matches(name).Any(match => match.Value == value));
    }

    [GeneratedRegex(@"(?<![\d.,x×])\d+(?:\.\d+)?(?![\d.,x×]|mm)", RegexOptions.CultureInvariant)]
    private static partial Regex NumberInNameRegex();
}
