namespace TenThousandHours.Questions.Sources;

internal sealed class LootXpSource : IQuestionSource
{
    public string Category => "loot-xp";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
    [
        StatQuestions.CreateGroup(
            catalog,
            "loot XP",
            [
                new StatRule("loot_xp", "loot XP", null)
                {
                    Min = 1,
                    ValueText = "How much loot XP does this {0} give?",
                    HighestText = "Which {0} gives the most loot XP?",
                    LowestText = "Which {0} gives the least loot XP?"
                }
            ])
    ];
}
