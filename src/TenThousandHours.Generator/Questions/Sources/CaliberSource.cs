using TenThousandHours.Services;

namespace TenThousandHours.Questions.Sources;

/// <summary>
/// The caliber of weapons and of magazines. The wrong answers are the nearest calibers of the same family
/// (<see cref="CaliberFamilies"/>); the answer is the first caliber of the item, and the other calibers it
/// accepts are never offered.
/// </summary>
internal sealed class CaliberSource : IQuestionSource
{
    private static readonly HashSet<string> LoggedUnknown = new(StringComparer.Ordinal);

    /// <summary>An item that can be asked about: the caliber, the calibers to keep out of the wrong answers, and the name to show.</summary>
    internal sealed record Entry(
        QuizItem Item,
        Caliber Answer,
        IReadOnlyList<Caliber> Wrong,
        string Name);

    /// <summary>Why items are left out of a pool. Counts are per item.</summary>
    internal sealed record PoolReport(
        IReadOnlyList<Entry> Entries,
        int WithoutCaliber,
        IReadOnlyList<string> Unknown,
        int TooFewWrongAnswers,
        IReadOnlyList<string> NameShowsCaliber,
        IReadOnlyList<string> ShortNameShowsCaliber,
        IReadOnlyList<string> NameEmpty);

    public string Category => "caliber";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
    [
        new QuestionGroup(
            "caliber",
            [
                CreateKind(catalog, "weapons", [.. ItemTypes.Guns, .. ItemTypes.Launchers]),
                CreateKind(catalog, "magazines", [ItemTypes.Magazine])
            ])
    ];

    /// <summary>The questions that can be asked about the items of these types, and what was left out.</summary>
    internal static PoolReport BuildPool(QuestionCatalog catalog, string[] types)
    {
        var entries = new List<Entry>();
        var unknown = new List<string>();
        var nameShows = new List<string>();
        var shortNameShows = new List<string>();
        var nameEmpty = new List<string>();
        var withoutCaliber = 0;
        var tooFew = 0;
        foreach (var item in catalog.Items.Where(item => types.Contains(item.Type)))
        {
            var text = item.Texts.GetValueOrDefault("caliber") ?? item.Texts.GetValueOrDefault("calibre");
            var tokens = text is null ? [] : CaliberFamilies.Parse(CleanCaliber(text));
            if (tokens.Count == 0)
            {
                withoutCaliber++;
                continue;
            }

            if (tokens[0].Caliber is not { } answer)
            {
                unknown.Add(tokens[0].Text);
                LogUnknownOnce(tokens[0].Text);
                continue;
            }

            var alsoAccepted = tokens.Skip(1).Select(token => token.Caliber).OfType<Caliber>().ToArray();
            if (CaliberFamilies.NearestCalibers(answer, alsoAccepted) is not { } wrong)
            {
                tooFew++;
                continue;
            }

            var shown = CaliberFamilies.CheckName(
                ItemNames.GetDisplayName(item.Name, item.ShortName, null), answer);
            if (shown.InsideWord)
            {
                nameShows.Add(item.Name);
                continue;
            }

            if (shown.Name.Length == 0)
            {
                nameEmpty.Add(item.Name);
                continue;
            }

            // The short name is printed on the tile picture.
            if (item.FeedShortName is { } tileText
                && CaliberFamilies.CheckName(tileText, answer) is { HadAlias: true } or { InsideWord: true })
            {
                shortNameShows.Add($"{item.Name} [{tileText}]");
                continue;
            }

            entries.Add(new Entry(item, answer, wrong, shown.Name));
        }

        return new PoolReport(entries, withoutCaliber, unknown, tooFew, nameShows, shortNameShows, nameEmpty);
    }

    private static QuestionKind CreateKind(QuestionCatalog catalog, string name, string[] types) =>
        QuestionKind.Create(
            name,
            BuildPool(catalog, types).Entries,
            entry => entry.Item.Key,
            (entry, random) =>
            {
                var wrong = entry.Wrong.ToArray();
                QuestionAnswers.Shuffle(wrong, random);
                var answers = wrong
                    .Take(CaliberFamilies.WrongAnswers)
                    .Select(caliber => new AnswerOption(new QuizAnswerOption(caliber.Name), false))
                    .Append(new AnswerOption(new QuizAnswerOption(entry.Answer.Name), true))
                    .ToList();
                return QuestionAnswers.AboutItem("What caliber is this?", entry.Item, entry.Name, answers, random);
            },
            entry => entry.Item);

    private static string CleanCaliber(string value) =>
        ItemNames.CollapseSpaces(WikiCatalogParser.CleanMarkup(value).Replace('×', 'x'));

    /// <summary>A caliber that is not in the table is never asked or offered; it is reported once per run.</summary>
    private static void LogUnknownOnce(string caliber)
    {
        lock (LoggedUnknown)
        {
            if (LoggedUnknown.Add(caliber))
            {
                Console.Error.WriteLine($"Caliber '{caliber}' is not in the caliber table; its weapons and magazines are not asked about.");
            }
        }
    }
}
