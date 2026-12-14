namespace TenThousandHours.Questions.Sources;

/// <summary>The less interesting part stats, and the parts that are not in "parts". Off by default (weight 0).</summary>
internal sealed class PartsOtherSource : IQuestionSource
{
    private static readonly string[] Magazines = [ItemTypes.Magazine];

    public string Category => "parts-other";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
    [
        StatQuestions.CreateGroup(
            catalog,
            "other parts",
            [PartsSource.Ergonomics(ItemTypes.OtherParts)],
            [PartsSource.Recoil(ItemTypes.OtherParts)]),
        StatQuestions.CreateGroup(
            catalog,
            "heat",
            [new StatRule("heat", "heat", [.. ItemTypes.OtherParts, .. ItemTypes.MuzzleDevices])]),
        StatQuestions.CreateGroup(
            catalog,
            "magazines",
            [
                new StatRule("capacity", "capacity", Magazines)
                {
                    Unit = "rounds",
                    Min = 1,
                    ValueText = "How many rounds does this {0} hold?",
                    HighestText = "Which {0} holds the most rounds?",
                    LowestText = "Which {0} holds the fewest rounds?"
                }
            ],
            [new StatRule("loadmodifier", "load speed modifier", Magazines) { Unit = "%" }]),
        StatQuestions.CreateGroup(
            catalog,
            "sights",
            [new StatRule("refresh_rate", "refresh rate", ItemTypes.OtherParts) { Unit = "Hz", Min = 1 }],
            [new StatRule("zeroing", "zeroing distance", ItemTypes.OtherParts) { Unit = "m", Min = 1 }])
    ];
}
