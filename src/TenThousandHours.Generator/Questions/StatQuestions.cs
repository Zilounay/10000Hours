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

    public string? ValueText { get; init; }

    public string? HighestText { get; init; }

    public string? LowestText { get; init; }

    public string Format(double value) =>
        value.ToString("0.####", CultureInfo.InvariantCulture)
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

    private sealed record Entry(QuizItem Item, StatRule Rule, double Value);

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
            pool => pool[0].Item.Type,
            pool => pool.Select(entry => entry.Value).Distinct().ToArray());
        return QuestionKind.Create(
            $"{name}: value",
            usable.SelectMany(pool => pool),
            entry => entry.Item.Key,
            (entry, random) =>
            {
                var rule = entry.Rule;
                var answers = QuestionAnswers
                    .BuildNumberChoices(
                        entry.Value,
                        valuesByType[entry.Item.Type],
                        rule.Min,
                        rule.Max,
                        rule.AnswerGap,
                        rule.SmallestStep,
                        random)
                    .Select(value => new AnswerOption(new QuizAnswerOption(rule.Format(value)), value == entry.Value))
                    .ToList();
                return answers.Count != 4
                    ? null
                    : QuestionAnswers.AboutItem(
                        GetText(rule.ValueText ?? $"What is the {rule.Name} of this {{0}}?", entry),
                        entry.Item,
                        ItemNames.GetDisplayName(entry.Item.Name, entry.Item.ShortName, null),
                        answers,
                        random);
            });
    }

    private static QuestionKind CreateComparisonKind(string name, Entry[][] pools)
    {
        var usable = pools.Where(pool => CountValues(pool) >= MinValuesToCompare).ToArray();
        var poolsByType = usable.ToDictionary(pool => pool[0].Item.Type);
        return QuestionKind.Create(
            $"{name}: compare",
            usable.SelectMany(pool => pool),
            entry => entry.Item.Key,
            (entry, random) =>
            {
                var options = QuestionAnswers.PickComparison(
                    entry, poolsByType[entry.Item.Type], option => option.Value, random);
                if (options is null)
                {
                    return null;
                }

                var rule = entry.Rule;
                var askHighest = random.Next(2) == 0;
                return QuestionAnswers.BetweenItems(
                    askHighest
                        ? GetText(rule.HighestText ?? $"Which {{0}} has the highest {rule.Name}?", entry)
                        : GetText(rule.LowestText ?? $"Which {{0}} has the lowest {rule.Name}?", entry),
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
            .SelectMany(rule => catalog.Items
                .Where(item => rule.Types is null || rule.Types.Contains(item.Type))
                .Where(item => item.Numbers.ContainsKey(rule.StatKey))
                .Select(item => new Entry(
                    item,
                    rule,
                    Math.Round(item.Numbers[rule.StatKey] * (rule.IsReduction ? -1 : 1), rule.Decimals)))
                .Where(entry => entry.Value >= rule.Min
                    && entry.Value <= rule.Max
                    && !NameShowsValue(entry)))
            .GroupBy(entry => entry.Item.Type)
            .Select(group => group.ToArray())
            .ToArray();

    private static int CountValues(Entry[] pool) => pool.Select(entry => entry.Value).Distinct().Count();

    private static string GetText(string text, Entry entry) =>
        string.Format(CultureInfo.InvariantCulture, text, ItemTypes.GetNoun(entry.Item.Type));

    /// <summary>"AK-74 5.45x39 30-round magazine" gives away a capacity of 30. Calibers do not count.</summary>
    private static bool NameShowsValue(Entry entry)
    {
        var value = Math.Abs(entry.Value).ToString("0.####", CultureInfo.InvariantCulture);
        return NumberInNameRegex().Matches(entry.Item.Name).Any(match => match.Value == value);
    }

    [GeneratedRegex(@"(?<![\d.,x×])\d+(?:\.\d+)?(?![\d.,x×]|mm)", RegexOptions.CultureInvariant)]
    private static partial Regex NumberInNameRegex();
}
