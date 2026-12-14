namespace TenThousandHours.Questions.Sources;

/// <summary>The slots inside rigs. T22 adds backpacks and cases.</summary>
internal sealed class SlotsSource : IQuestionSource
{
    public string Category => "slots";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
    [
        CreateGroup(catalog, "chest rigs", "Chest rig"),
        CreateGroup(catalog, "armored chest rigs", "Armored chest rig")
    ];

    private static QuestionGroup CreateGroup(QuestionCatalog catalog, string name, string type) =>
        StatQuestions.CreateGroup(
            catalog,
            name,
            [
                new StatRule("slots", "slots", [type])
                {
                    Min = 1,
                    ValueText = "How many slots does this {0} have?",
                    HighestText = "Which {0} has the most slots?",
                    LowestText = "Which {0} has the fewest slots?"
                }
            ]);
}
