namespace TenThousandHours.Questions.Sources;

/// <summary>Use time of food and meds, and grenades. T26 adds the rest.</summary>
internal sealed class SuppliesSource : IQuestionSource
{
    private static readonly string[] Meds = ["Medkit", "Injury treatment", "Pills", "Balm", "Injector"];

    private static readonly string[] Grenades =
        ["Fragmentation grenade", "Impact fragmentation grenade", "Smoke grenade", "Stun grenade", "Gas grenade"];

    public string Category => "supplies";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
    [
        StatQuestions.CreateGroup(catalog, "food", [UseTime(["Food"], "consume")]),
        StatQuestions.CreateGroup(catalog, "meds", [UseTime(Meds, "use")]),
        StatQuestions.CreateGroup(
            catalog,
            "grenades",
            [
                new StatRule("explosion_delay", "fuze time", Grenades)
                {
                    Unit = "s",
                    Min = 0.5,
                    SmallestStep = 0.5,
                    HighestText = "Which {0} has the longest fuze time?",
                    LowestText = "Which {0} has the shortest fuze time?"
                }
            ],
            [
                new StatRule("concussion_distance", "contusion radius", Grenades)
                {
                    Unit = "m",
                    Min = 1,
                    HighestText = "Which {0} has the largest contusion radius?",
                    LowestText = "Which {0} has the smallest contusion radius?"
                }
            ])
    ];

    private static StatRule UseTime(string[] types, string verb) => new("use_time", "use time", types)
    {
        Unit = "s",
        Min = 1,
        ValueText = $"How long does it take to {verb} this {{0}}?",
        HighestText = $"Which {{0}} takes the longest to {verb}?",
        LowestText = $"Which {{0}} is the fastest to {verb}?"
    };
}
