namespace TenThousandHours.Questions.Sources;

/// <summary>Ergonomics, rate of fire and range of guns.</summary>
internal sealed class WeaponsSource : IQuestionSource
{
    // Below this the wiki means "semi-automatic" (30 or 40 for every such gun).
    private const double SlowestAutomaticFire = 300;

    public string Category => "weapons";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
    [
        StatQuestions.CreateGroup(
            catalog,
            "ergonomics",
            [new StatRule("ergonomics", "ergonomics", ItemTypes.Guns) { Min = 0, Max = 100, SmallestStep = 0.5 }]),
        StatQuestions.CreateGroup(
            catalog,
            "rate of fire",
            [
                new StatRule("rof", "rate of fire", ItemTypes.AutomaticGuns)
                {
                    Unit = "rpm",
                    Min = SlowestAutomaticFire
                }
            ]),
        StatQuestions.CreateGroup(
            catalog,
            "range",
            [new StatRule("range", "effective range", ItemTypes.Guns) { Unit = "m", Min = 1 }])
    ];
}
