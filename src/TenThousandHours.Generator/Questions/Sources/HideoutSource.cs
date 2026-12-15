using System.Globalization;
using System.Text.RegularExpressions;

namespace TenThousandHours.Questions.Sources;

/// <summary>
/// The hideout (T47): what it takes to build a station level. Three kinds in one group: how many of an item a level
/// needs, what a level costs in money, and which trader or skill level a level asks for. Only levels the catalog
/// calls <see cref="QuizHideoutLevel.Usable"/> are asked about.
/// </summary>
internal sealed partial class HideoutSource : IQuestionSource
{
    private const int MaxLoyaltyLevel = 4;

    /// <summary>A currency needs this many different amounts, or a question would have to invent wrong answers.</summary>
    private const int MinAmounts = 4;

    public string Category => "hideout";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog)
    {
        var levels = catalog.HideoutLevels.Where(level => level.Usable).ToArray();
        return
        [
            new QuestionGroup("hideout",
            [
                // Weighted by pool size (about 290, 28 and 14 subjects): 4:1:1, so the small pools do not repeat daily.
                BuildCount(catalog, levels).WithWeight(4),
                BuildMoney(levels),
                BuildRequirement(catalog, levels)
            ])
        ];
    }

    // "the Medstation level 2"
    private static string LevelName(QuizHideoutLevel level) => $"the {level.Station} level {level.Level}";

    // ---- build-count ----------------------------------------------------------------------------------------------

    private sealed record CountSubject(QuizHideoutLevel Level, QuizItem Item, int Count);

    private static QuestionKind BuildCount(QuestionCatalog catalog, QuizHideoutLevel[] levels)
    {
        var items = catalog.Items.ToDictionary(item => item.PageId);
        var rows = levels
            .SelectMany(level => level.Items
                .Where(row => !row.IsPreset && row.PageId is not null && IsWhole(row.Count))
                .Select(row => (Level: level, Row: row)))
            .Where(entry => items.ContainsKey(entry.Row.PageId!.Value))
            .Select(entry => new CountSubject(entry.Level, items[entry.Row.PageId!.Value], (int)entry.Row.Count))
            .ToArray();

        // The same item twice in one level (found in raid and not) would have two right answers.
        var pool = rows
            .Where(row => rows.Count(other => other.Level.Key == row.Level.Key && other.Item.PageId == row.Item.PageId) == 1)
            .Where(row => !ShowsNumber(row.Item, row.Count))
            .ToArray();
        var allCounts = rows.Select(row => row.Count).Distinct().ToArray();

        return QuestionKind.Create(
            "build-count",
            pool,
            subject => $"{subject.Level.Key}-{subject.Item.PageId}",
            (subject, random) =>
            {
                var others = PickCounts(subject, rows, allCounts, random);
                if (others is null)
                {
                    return null;
                }

                var answers = others
                    .Select(count => new AnswerOption(new QuizAnswerOption(Count(count)), false))
                    .Append(new AnswerOption(new QuizAnswerOption(Count(subject.Count)), true))
                    .ToList();
                return QuestionAnswers.AboutItem(
                    $"How many of these do you need to build {LevelName(subject.Level)}?",
                    subject.Item,
                    subject.Item.Name,
                    answers,
                    random);
            },
            subject => subject.Item);

        static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Three wrong counts: what the hideout asks of the same item elsewhere first, then the nearest counts that exist
    /// anywhere in the hideout.
    /// </summary>
    private static int[]? PickCounts(CountSubject subject, CountSubject[] rows, int[] allCounts, Random random)
    {
        var same = rows
            .Where(row => row.Item.PageId == subject.Item.PageId && row.Count != subject.Count)
            .Select(row => row.Count)
            .Distinct()
            .ToList();
        QuestionAnswers.Shuffle(same, random);
        var picked = same.Take(3).ToList();
        foreach (var count in allCounts
            .Where(count => count != subject.Count && !picked.Contains(count))
            .OrderBy(count => Math.Abs(count - subject.Count))
            .ThenBy(count => count))
        {
            if (picked.Count == 3)
            {
                break;
            }

            picked.Add(count);
        }

        return picked.Count == 3 ? [.. picked] : null;
    }

    /// <summary>The name or short name prints the number ("... 10 ..."), which would give the answer away.</summary>
    private static bool ShowsNumber(QuizItem item, int count) =>
        new[] { item.Name, item.ShortName, item.FeedShortName }
            .Where(name => name is not null)
            .SelectMany(name => Digits().Matches(name!).Select(match => match.Value))
            .Any(number => number == count.ToString(CultureInfo.InvariantCulture));

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    private static bool IsWhole(double value) => value >= 1 && value == Math.Floor(value);

    // ---- build-money ----------------------------------------------------------------------------------------------

    private sealed record MoneySubject(QuizHideoutLevel Level, MoneyAmount Money);

    private static QuestionKind BuildMoney(QuizHideoutLevel[] levels)
    {
        var all = levels
            .SelectMany(level => level.Money.Select(money => new MoneySubject(level, money)))
            .ToArray();
        // Only currencies with enough different amounts (roubles; the 2 euro and 1 dollar amounts are too few).
        var currencies = all
            .GroupBy(subject => subject.Money.Currency)
            .Where(group => group.Select(subject => subject.Money.Amount).Distinct().Count() >= MinAmounts)
            .Select(group => group.Key)
            .ToHashSet();
        var pool = all
            .Where(subject => currencies.Contains(subject.Money.Currency)
                // One cost per level, or the question has two right answers.
                && subject.Level.Money.Count(money => money.Currency == subject.Money.Currency) == 1)
            .ToArray();

        return QuestionKind.Create(
            "build-money",
            pool,
            subject => $"{subject.Level.Key}-{subject.Money.Currency}",
            (subject, random) =>
            {
                var amounts = all
                    .Where(other => other.Money.Currency == subject.Money.Currency)
                    .Select(other => other.Money.Amount)
                    .Distinct()
                    .ToArray();
                var choices = QuestionAnswers.BuildNumberChoices(
                    subject.Money.Amount, amounts, 1, double.MaxValue, 0.1, 1, random, onlyExisting: true);
                if (choices.Count != 4 || choices.Distinct().Count() != 4)
                {
                    return null;
                }

                var answers = choices
                    .Select(amount => new AnswerOption(
                        new QuizAnswerOption(FormatMoney(amount, subject.Money.Currency)),
                        amount == subject.Money.Amount))
                    .ToList();
                return QuestionAnswers.Create(
                    $"How many {CurrencyName(subject.Money.Currency)} does it cost to build {LevelName(subject.Level)}?",
                    answers,
                    random);
            });
    }

    private static string CurrencyName(string currency) => currency.ToUpperInvariant() switch
    {
        "RUB" => "roubles",
        "USD" => "dollars",
        "EUR" => "euros",
        _ => currency
    };

    private static string FormatMoney(double amount, string currency)
    {
        var text = amount.ToString("N0", CultureInfo.InvariantCulture);
        return currency.ToUpperInvariant() switch
        {
            "RUB" => $"{text} ₽",
            "USD" => $"${text}",
            "EUR" => $"€{text}",
            _ => $"{text} {currency}"
        };
    }

    // ---- build-requirement ----------------------------------------------------------------------------------------

    private sealed record Requirement(QuizHideoutLevel Level, bool IsTrader, string Name, int Value)
    {
        public string Label => IsTrader ? $"{Name} loyalty level {Value}" : $"{Name} level {Value}";
    }

    private static QuestionKind BuildRequirement(QuestionCatalog catalog, QuizHideoutLevel[] levels)
    {
        var all = levels
            .SelectMany(level => level.Traders
                .Select(trader => new Requirement(level, true, trader.Trader, trader.Level))
                .Concat(level.Skills.Select(skill => new Requirement(level, false, skill.SkillName, skill.Level))))
            .ToArray();
        // Traders: the hideout's own and the ones with four loyalty levels (not Fence, not Ref). Skills: the ones the hideout asks for.
        var traders = all.Where(requirement => requirement.IsTrader).Select(requirement => requirement.Name)
            .Concat(catalog.TraderLevels
                .Where(level => level.TraderLevelCount >= MaxLoyaltyLevel
                    && level.Trader is not ("Fence" or QuestionCatalog.ExcludedBarterTrader))
                .Select(level => level.Trader))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();
        var skills = all.Where(requirement => !requirement.IsTrader).Select(requirement => requirement.Name)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();

        return QuestionKind.Create(
            "build-requirement",
            all,
            requirement => $"{requirement.Level.Key}-{(requirement.IsTrader ? "trader" : "skill")}-{requirement.Name}",
            (requirement, random) =>
            {
                var names = requirement.IsTrader ? traders : skills;
                var maxValue = requirement.IsTrader
                    ? MaxLoyaltyLevel
                    : Math.Max(requirement.Value + 2, all.Where(other => !other.IsTrader).Max(other => other.Value) + 1);
                // Everything this level really asks for is a right answer, so it is never offered as a wrong one.
                var real = all
                    .Where(other => other.Level.Key == requirement.Level.Key && other.IsTrader == requirement.IsTrader)
                    .Select(other => other.Label)
                    .ToHashSet();
                var sameName = new List<Requirement>();
                var otherName = new List<Requirement>();
                foreach (var name in names)
                {
                    for (var value = 1; value <= maxValue; value++)
                    {
                        var candidate = requirement with { Name = name, Value = value };
                        if (real.Contains(candidate.Label))
                        {
                            continue;
                        }

                        var near = Math.Abs(value - requirement.Value) <= 1;
                        if (name == requirement.Name && near)
                        {
                            sameName.Add(candidate);
                        }
                        else if (name != requirement.Name && value == requirement.Value)
                        {
                            otherName.Add(candidate);
                        }
                    }
                }

                // Other traders and skills at the other levels come last, nearest first.
                var rest = names
                    .SelectMany(name => Enumerable.Range(1, maxValue).Select(value => requirement with { Name = name, Value = value }))
                    .Where(candidate => !real.Contains(candidate.Label)
                        && !sameName.Contains(candidate)
                        && !otherName.Contains(candidate))
                    .OrderBy(candidate => Math.Abs(candidate.Value - requirement.Value))
                    .ThenBy(candidate => candidate.Name, StringComparer.Ordinal)
                    .ToList();
                QuestionAnswers.Shuffle(sameName, random);
                QuestionAnswers.Shuffle(otherName, random);

                var wanted = Math.Min(sameName.Count, random.Next(1, 3));
                var picked = sameName.Take(wanted).ToList();
                picked.AddRange(otherName.Take(3 - picked.Count));
                picked.AddRange(sameName.Skip(wanted).Take(3 - picked.Count));
                picked.AddRange(rest.Take(3 - picked.Count));
                picked = [.. picked.DistinctBy(candidate => candidate.Label)];
                if (picked.Count < 3)
                {
                    return null;
                }

                var answers = picked
                    .Take(3)
                    .Select(candidate => new AnswerOption(new QuizAnswerOption(candidate.Label), false))
                    .Append(new AnswerOption(new QuizAnswerOption(requirement.Label), true))
                    .ToList();
                return QuestionAnswers.Create(
                    requirement.IsTrader
                        ? $"What trader loyalty level do you need to build {LevelName(requirement.Level)}?"
                        : $"What skill level do you need to build {LevelName(requirement.Level)}?",
                    answers,
                    random);
            });
    }
}
