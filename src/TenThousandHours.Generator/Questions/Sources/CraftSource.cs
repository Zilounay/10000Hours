using System.Globalization;
using System.Text.RegularExpressions;

namespace TenThousandHours.Questions.Sources;

/// <summary>
/// The hideout crafts (T49): which ingredient a craft needs, how many of it, and which craft takes longest or shortest.
/// One group per station with at least <see cref="MinCraftsPerStation"/> usable crafts, so the stations take equal turns.
/// Only crafts everybody can do are asked about: no quest items, no edition-only crafts, no fractional counts, no
/// crafts without inputs. The catalog keeps every craft (<see cref="QuestionCatalog.Crafts"/>); the "other recipes of
/// this product" checks look at all of them, also at the ones that are never asked.
/// T50 adds the "craft-into" kind (with invalid crafts) in <see cref="CreateGroups"/>; every kind here is a method of its
/// own and only shares <see cref="CraftContext"/>.
/// </summary>
internal sealed partial class CraftSource : IQuestionSource
{
    private const int MinCraftsPerStation = 15;

    /// <summary>The durations of the four answers differ by at least this share (of the larger one).</summary>
    private const double TimeGap = 0.05;

    public string Category => "crafts";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog)
    {
        var context = new CraftContext(catalog);
        return context.Stations
            .Select(station => new QuestionGroup(
                station.Name,
                [
                    Ingredient(context, station),
                    IngredientCount(context, station),
                    CraftTime(context, station)
                    // T50: add CraftInto(context, station) here. It needs context.All (every craft of the feed)
                    // and each craft's FeedItemId; nothing in this file depends on the order of the kinds.
                ]))
            .ToArray();
    }

    // ---- shared ---------------------------------------------------------------------------------------------------

    /// <summary>The usable crafts per station, and the lookups the kinds share.</summary>
    internal sealed class CraftContext
    {
        public CraftContext(QuestionCatalog catalog)
        {
            Items = catalog.Items.ToDictionary(item => item.PageId);
            All = catalog.Crafts;
            Stations = catalog.Crafts
                .Where(IsAskable)
                .Where(craft => Items.ContainsKey(craft.Product.PageId!.Value))
                .GroupBy(craft => craft.Station)
                .Where(group => group.Count() >= MinCraftsPerStation)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new Station(group.Key, group.OrderBy(craft => craft.Id, StringComparer.Ordinal).ToArray()))
                .ToArray();
        }

        public IReadOnlyDictionary<long, QuizItem> Items { get; }

        /// <summary>Every craft of the feed, also the ones that are never asked.</summary>
        public IReadOnlyList<QuizCraft> All { get; }

        public IReadOnlyList<Station> Stations { get; }

        public QuizItem Product(QuizCraft craft) => Items[craft.Product.PageId!.Value];

        /// <summary>Every craft of the feed that gives this product (the page of the item; a preset counts as its weapon).</summary>
        public IEnumerable<QuizCraft> RecipesOf(QuizCraft craft) =>
            All.Where(other => other.Product.PageId == craft.Product.PageId);

        private static bool IsAskable(QuizCraft craft) =>
            craft.Usable
            && craft.QuestItemIds.Count == 0
            && craft.GameEditions.Count == 0
            && craft.Items.Count > 0
            && craft.Product.PageId is not null
            && IsWhole(craft.Product.Count)
            && craft.Items.All(item => item.PageId is not null && IsWhole(item.Count));
    }

    internal sealed record Station(string Name, QuizCraft[] Crafts);

    private static bool IsWhole(double count) => count >= 1 && Math.Abs(count - Math.Round(count)) < 1e-9;

    private static int Whole(double count) => (int)Math.Round(count);

    /// <summary>The inputs that are used up and can be shown as an answer (no tools, no presets, known items).</summary>
    private static IEnumerable<RecipeItem> Consumed(CraftContext context, QuizCraft craft) =>
        craft.Items.Where(item => !item.Tool && !item.IsPreset && context.Items.ContainsKey(item.PageId!.Value));

    /// <summary>The input's name is in the product's name or the other way round, or they are colour variants.</summary>
    private static bool Leaks(QuizItem product, QuizItem input) =>
        product.VariantKey == input.VariantKey
        || Names(product).Any(left => Names(input).Any(right =>
            left.Contains(right, StringComparison.OrdinalIgnoreCase)
            || right.Contains(left, StringComparison.OrdinalIgnoreCase)));

    private static string[] Names(QuizItem item) =>
        new[] { item.Name, item.ShortName, item.FeedShortName }
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => ItemNames.CollapseSpaces(name!))
            .Distinct()
            .ToArray();

    // ---- ingredient -----------------------------------------------------------------------------------------------

    /// <summary>
    /// "Which of these do you need to craft this at the Lavatory?": one consumed input of the craft against inputs of
    /// other crafts at the station that no recipe of this product uses (not even as a tool).
    /// </summary>
    private static QuestionKind Ingredient(CraftContext context, Station station)
    {
        var inputs = station.Crafts
            .SelectMany(craft => Consumed(context, craft))
            .Select(item => context.Items[item.PageId!.Value])
            .DistinctBy(item => item.PageId)
            .ToArray();

        return QuestionKind.Create(
            "ingredient",
            station.Crafts.Where(craft => RightAnswers(context, craft).Length > 0),
            craft => craft.Id,
            (craft, random) =>
            {
                var product = context.Product(craft);
                var right = RightAnswers(context, craft);
                var correct = right[random.Next(right.Length)];

                var used = context.RecipesOf(craft)
                    .SelectMany(recipe => recipe.Items)
                    .Select(item => item.PageId)
                    .ToHashSet();
                var candidates = inputs
                    .Where(item => !used.Contains(item.PageId) && !Leaks(product, item))
                    .ToList();
                QuestionAnswers.Shuffle(candidates, random);
                if (AnswerPicker.Fill([correct], [candidates, candidates, candidates], item => item) is not { } wrong)
                {
                    return null;
                }

                var answers = wrong
                    .Select(item => new AnswerOption(new QuizAnswerOption(item.Name, item.ImagePageId), false))
                    .Append(new AnswerOption(new QuizAnswerOption(correct.Name, correct.ImagePageId), true))
                    .ToList();
                return QuestionAnswers.AboutItem(
                    $"Which of these do you need to craft this at the {station.Name}?",
                    product,
                    ItemNames.GetDisplayName(product.Name, product.ShortName, null),
                    answers,
                    random);
            },
            craft => context.Product(craft));
    }

    private static QuizItem[] RightAnswers(CraftContext context, QuizCraft craft)
    {
        var product = context.Product(craft);
        return Consumed(context, craft)
            .Select(item => context.Items[item.PageId!.Value])
            .Where(item => !Leaks(product, item))
            .ToArray();
    }

    // ---- ingredient-count -----------------------------------------------------------------------------------------

    private sealed record CountSubject(QuizCraft Craft, QuizItem Input, int Count);

    /// <summary>
    /// "How many of these does it take to craft 3x Can of condensed milk at the Nutrition Unit?": the count of one
    /// consumed input. The wrong counts are counts that exist among the station's inputs, nearest first.
    /// </summary>
    private static QuestionKind IngredientCount(CraftContext context, Station station)
    {
        var rows = station.Crafts
            .SelectMany(craft => Consumed(context, craft)
                .Where(item => craft.Items.Count(other => other.PageId == item.PageId) == 1)
                .Select(item => new CountSubject(craft, context.Items[item.PageId!.Value], Whole(item.Count))))
            .Where(row => !ShowsNumber(row.Input, row.Count))
            .Where(row => context.RecipesOf(row.Craft).All(other => other.Id == row.Craft.Id || SameCount(other, row)))
            .ToArray();
        var stationCounts = station.Crafts
            .SelectMany(craft => craft.Items.Where(item => !item.Tool).Select(item => (double)Whole(item.Count)))
            .Distinct()
            .ToArray();

        return QuestionKind.Create(
            "ingredient-count",
            rows,
            row => $"{row.Craft.Id}:{row.Input.PageId}",
            (row, random) =>
            {
                var counts = QuestionAnswers.BuildNumberChoices(
                    row.Count, stationCounts, 1, int.MaxValue, 0, 1, random, onlyExisting: true);
                if (counts.Count != 4 || counts.Distinct().Count() != 4)
                {
                    return null;
                }

                var product = context.Product(row.Craft);
                var amount = Whole(row.Craft.Product.Count);
                var made = amount > 1 ? $"{amount}x {product.Name}" : product.Name;
                var answers = counts
                    .Select(count => new AnswerOption(
                        new QuizAnswerOption(((int)count).ToString(CultureInfo.InvariantCulture)),
                        (int)count == row.Count))
                    .ToList();
                return QuestionAnswers.AboutItem(
                    $"How many of these does it take to craft {made} at the {station.Name}?",
                    row.Input,
                    ItemNames.GetDisplayName(row.Input.Name, row.Input.ShortName, null),
                    answers,
                    random);
            },
            row => row.Input);
    }

    /// <summary>Another recipe of the same product needs the same count of the input (none at all is a different count).</summary>
    private static bool SameCount(QuizCraft other, CountSubject row) =>
        other.Items.Where(item => item.PageId == row.Input.PageId).Select(item => item.Count).SequenceEqual([(double)row.Count]);

    /// <summary>The name prints the number ("... 10 ..."), which would give the answer away.</summary>
    private static bool ShowsNumber(QuizItem item, int count) =>
        Names(item)
            .SelectMany(name => Digits().Matches(name).Select(match => match.Value))
            .Any(number => number == count.ToString(CultureInfo.InvariantCulture));

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    // ---- craft-time -----------------------------------------------------------------------------------------------

    private sealed record TimedCraft(QuizCraft Craft, QuizItem Product);

    /// <summary>
    /// "Which of these Workbench crafts takes the longest?" (or "shortest"): four products of one station that have one
    /// recipe only, with durations at least 5% apart. The reveal shows each duration.
    /// </summary>
    private static QuestionKind CraftTime(CraftContext context, Station station)
    {
        var pool = station.Crafts
            .Where(craft => context.RecipesOf(craft).Count() == 1)
            .Select(craft => new TimedCraft(craft, context.Product(craft)))
            .ToArray();
        return QuestionKind.Create(
            "craft-time",
            pool,
            entry => entry.Craft.Id,
            (entry, random) =>
            {
                var options = QuestionAnswers.PickComparison(
                    entry, pool, option => option.Craft.DurationSeconds, option => option.Product, random);
                if (options is null || !AreApart(options.Select(option => (double)option.Craft.DurationSeconds)))
                {
                    return null;
                }

                var longest = random.Next(2) == 0;
                return QuestionAnswers.BetweenItems(
                    $"Which of these {station.Name} crafts takes the {(longest ? "longest" : "shortest")}?",
                    options,
                    longest
                        ? options.MaxBy(option => option.Craft.DurationSeconds)!
                        : options.MinBy(option => option.Craft.DurationSeconds)!,
                    option => option.Product,
                    option => FormatDuration(option.Craft.DurationSeconds),
                    random);
            });
    }

    private static bool AreApart(IEnumerable<double> durations)
    {
        var sorted = durations.Order().ToArray();
        return sorted.Zip(sorted.Skip(1)).All(pair => pair.Second - pair.First >= TimeGap * pair.Second);
    }

    /// <summary>"1 h 44 min", "45 min", "2 h", "1 min 30 s".</summary>
    internal static string FormatDuration(int seconds)
    {
        var parts = new List<string>();
        var hours = seconds / 3600;
        var minutes = seconds % 3600 / 60;
        var rest = seconds % 60;
        if (hours > 0)
        {
            parts.Add($"{hours} h");
        }

        if (minutes > 0)
        {
            parts.Add($"{minutes} min");
        }

        if (rest > 0 || parts.Count == 0)
        {
            parts.Add($"{rest} s");
        }

        return string.Join(' ', parts);
    }
}
