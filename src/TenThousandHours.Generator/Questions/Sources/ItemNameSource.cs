using TenThousandHours.Services;

namespace TenThousandHours.Questions.Sources;

/// <summary>What "Name this item" needs besides the catalog.</summary>
/// <param name="List">The hand-made entries and deny lists (<c>item-names.json</c>).</param>
/// <param name="ImageDirectory">
/// The image folder. When set, an item whose clean picture file is missing there is not asked (the export would show
/// the question without a picture). Null: the catalog's <see cref="QuestionCatalog.CleanImages"/> alone decides.
/// </param>
/// <param name="Warn">Where the file's problems go (a name that matches no item...).</param>
internal sealed record ItemNameSettings(ItemNameList List, string? ImageDirectory = null, Action<string>? Warn = null)
{
    public bool HasCleanPicture(QuestionCatalog catalog, QuizItem item) =>
        catalog.CleanImages.TryGetValue(item.PageId, out var fileName)
        && (ImageDirectory is null || File.Exists(Path.Combine(ImageDirectory, fileName)));
}

/// <summary>
/// "What is this item called?" over the item's clean picture (no short name printed on it), with text answers (plan 3.5).
/// Two kinds take turns: look-alikes (real names, possibly filled up with misspellings) and misspellings. The subjects
/// and their wrong answers come from <see cref="ItemNameCandidates"/>; this only puts the question together.
/// </summary>
internal sealed class ItemNameSource : IQuestionSource
{
    public const string QuestionText = "What is this item called?";

    private static readonly Lazy<ItemNameSettings> FileSettings = new(() =>
        new ItemNameSettings(ItemNameList.Load(Path.Combine(AppContext.BaseDirectory, ItemNameList.FileName))));

    private static ItemNameSettings? _configured;
    private readonly ItemNameSettings? _settings;

    /// <summary>Uses the settings given to <see cref="Configure"/>, or else <c>item-names.json</c> next to the program.</summary>
    public ItemNameSource()
    {
    }

    internal ItemNameSource(ItemNameSettings settings)
    {
        _settings = settings;
    }

    public string Category => "item-names";

    /// <summary>Called once at start-up by the program, with the loaded file, the image folder and a logger.</summary>
    internal static void Configure(ItemNameSettings settings) => _configured = settings;

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog)
    {
        var settings = Settings;
        var candidates = Candidates(catalog, settings);
        foreach (var warning in candidates.Warnings)
        {
            settings.Warn?.Invoke($"{ItemNameList.FileName}: {warning}");
        }

        return
        [
            new QuestionGroup("item names",
            [
                Kind("look-alike", candidates.Subjects.Where(subject => subject.Mode != ItemNameMode.Misspelling)),
                Kind("misspelling", candidates.Subjects.Where(subject => subject.Mode == ItemNameMode.Misspelling))
            ])
        ];
    }

    /// <summary>The settings in use; reading the file fails here when it is malformed.</summary>
    internal ItemNameSettings Settings => _settings ?? _configured ?? FileSettings.Value;

    internal static ItemNameCandidateSet Candidates(QuestionCatalog catalog, ItemNameSettings settings) =>
        ItemNameCandidates.Build(catalog, settings.List, item => settings.HasCleanPicture(catalog, item));

    internal static GeneratedQuizQuestion Ask(ItemNameSubject subject, Random random)
    {
        var detail = string.Equals(subject.Item.Name, subject.Label, StringComparison.Ordinal) ? null : subject.Item.Name;
        var answers = subject.WrongLabels
            .Select(label => new AnswerOption(new QuizAnswerOption(label), false))
            .Append(new AnswerOption(new QuizAnswerOption(subject.Label, RevealDetail: detail), true))
            .ToList();
        return QuestionAnswers.Create(QuestionText, answers, random) with
        {
            QuestionImageKey = ExtraImageSync.KeyFor(subject.Item.PageId)
        };
    }

    private static QuestionKind Kind(string name, IEnumerable<ItemNameSubject> subjects) =>
        QuestionKind.Create(name, subjects, subject => subject.Item.Key, Ask, subject => subject.Item);
}
