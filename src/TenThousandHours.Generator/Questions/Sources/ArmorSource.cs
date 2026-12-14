namespace TenThousandHours.Questions.Sources;

/// <summary>Armor class, durability and the ricochet chance of helmets.</summary>
internal sealed class ArmorSource : IQuestionSource
{
    private const string RicochetStatKey = "ricochetchance";

    private sealed record RicochetEntry(QuizItem Item, string Chance);

    public string Category => "armor";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
    [
        StatQuestions.CreateGroup(
            catalog,
            "armor class",
            [
                new StatRule("armor", "armor class", ItemTypes.HardArmor) { Min = 1, Max = 6 },
                // The soft armor of a vest is always class 2 or 3; its plates make the difference.
                new StatRule("default_plates_armor_class", "default plates class", ItemTypes.PlateCarriers)
                {
                    Min = 1,
                    Max = 6,
                    ValueText = "What armor class are the default plates of this {0}?",
                    HighestText = "Which {0} comes with plates of the highest armor class?",
                    LowestText = "Which {0} comes with plates of the lowest armor class?"
                }
            ]),
        StatQuestions.CreateGroup(
            catalog,
            "durability",
            [
                new StatRule("durability", "durability", [.. ItemTypes.HardArmor, .. ItemTypes.PlateCarriers])
                {
                    Min = 1
                }
            ]),
        new QuestionGroup("ricochet", [CreateRicochetKind(catalog)])
    ];

    /// <summary>
    /// The wiki only says High, Medium or Low, so the question asks for the one helmet with a given chance among
    /// three that have another. Most are High: half of the time the subject is therefore one of three that share
    /// its chance, and the odd one out is the answer.
    /// </summary>
    private static QuestionKind CreateRicochetKind(QuestionCatalog catalog)
    {
        var helmets = catalog.Items
            .Where(item => item.Type == ItemTypes.Helmet && item.Texts.ContainsKey(RicochetStatKey))
            .Select(item => new RicochetEntry(item, item.Texts[RicochetStatKey].ToLowerInvariant()))
            .Where(entry => entry.Chance is "high" or "medium" or "low")
            .ToArray();
        return QuestionKind.Create(
            "ricochet chance",
            helmets,
            entry => entry.Item.Key,
            (entry, random) =>
            {
                var alike = helmets.Where(helmet => helmet != entry && helmet.Chance == entry.Chance).ToArray();
                var others = helmets.Where(helmet => helmet.Chance != entry.Chance).ToArray();
                QuestionAnswers.Shuffle(alike, random);
                QuestionAnswers.Shuffle(others, random);

                RicochetEntry[] options;
                RicochetEntry correct;
                if (random.Next(2) == 0 && alike.Length >= 2 && others.Length >= 1)
                {
                    correct = others[0];
                    options = [correct, entry, .. alike.Take(2)];
                }
                else if (others.Length >= 3)
                {
                    correct = entry;
                    options = [correct, .. others.Take(3)];
                }
                else
                {
                    return null;
                }

                return QuestionAnswers.BetweenItems(
                    $"Which helmet has a {correct.Chance} ricochet chance?",
                    options,
                    correct,
                    option => option.Item,
                    option => $"Ricochet chance: {option.Chance}",
                    random);
            });
    }
}
