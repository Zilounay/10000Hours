using TenThousandHours.Services;

namespace TenThousandHours.Questions.Sources;

/// <summary>The caliber of weapons and of magazines. T28 replaces how the wrong answers are chosen.</summary>
internal sealed class CaliberSource : IQuestionSource
{
    private sealed record Entry(QuizItem Item, string Caliber)
    {
        public string Key { get; } = Caliber.Replace(" ", string.Empty).ToLowerInvariant();
    }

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

    private static QuestionKind CreateKind(QuestionCatalog catalog, string name, string[] types)
    {
        var entries = catalog.Items
            .Where(item => types.Contains(item.Type))
            .Select(item => (Item: item, Text: item.Texts.GetValueOrDefault("caliber")
                ?? item.Texts.GetValueOrDefault("calibre")))
            .Where(entry => entry.Text is not null)
            .Select(entry => new Entry(entry.Item, CleanCaliber(entry.Text!)))
            .Where(entry => entry.Caliber.Length > 0)
            .ToArray();
        var calibers = entries.DistinctBy(entry => entry.Key).ToArray();
        return QuestionKind.Create(
            name,
            calibers.Length < 4 ? [] : entries,
            entry => entry.Item.Key,
            (entry, random) =>
            {
                var others = calibers.Where(caliber => caliber.Key != entry.Key).ToArray();
                QuestionAnswers.Shuffle(others, random);
                var answers = others
                    .Take(3)
                    .Select(other => new AnswerOption(new QuizAnswerOption(other.Caliber), false))
                    .Append(new AnswerOption(new QuizAnswerOption(entry.Caliber), true))
                    .ToList();
                return QuestionAnswers.AboutItem(
                    "What caliber is this?", entry.Item, GetItemName(entry), answers, random);
            });
    }

    private static string CleanCaliber(string value) =>
        ItemNames.CollapseSpaces(WikiCatalogParser.CleanMarkup(value).Replace('×', 'x'));

    private static string GetItemName(Entry entry)
    {
        var name = ItemNames.GetDisplayName(entry.Item.Name, entry.Item.ShortName, entry.Caliber);
        var answer = entry.Caliber.ToLowerInvariant();
        var kept = name
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token.Length < 3
                || !token.Any(char.IsDigit)
                || !answer.StartsWith(token.ToLowerInvariant(), StringComparison.Ordinal))
            .ToArray();
        return kept.Length == 0 ? name : string.Join(' ', kept);
    }
}
