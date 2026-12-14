namespace TenThousandHours.Questions.Sources;

/// <summary>Ergonomics and recoil of foregrips, pistol grips, stocks and muzzle devices.</summary>
internal sealed class PartsSource : IQuestionSource
{
    public string Category => "parts";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
    [
        CreateGroup(catalog, "foregrips", ItemTypes.Foregrips),
        CreateGroup(catalog, "pistol grips", ItemTypes.PistolGrips),
        CreateGroup(catalog, "stocks", ItemTypes.Stocks),
        CreateGroup(catalog, "muzzle devices", ItemTypes.MuzzleDevices)
    ];

    private static QuestionGroup CreateGroup(QuestionCatalog catalog, string name, string[] types) =>
        StatQuestions.CreateGroup(catalog, name, [Ergonomics(types)], [Recoil(types)]);

    internal static StatRule Ergonomics(string[] types) => new("ergonomics", "ergonomics", types)
    {
        SmallestStep = 0.5
    };

    /// <summary>
    /// The wiki stores a reduction in percent, so the values are negative. Parts that do not change the recoil are
    /// left out.
    /// </summary>
    internal static StatRule Recoil(string[] types) => new("recoil", "recoil", types)
    {
        IsReduction = true,
        Unit = "%",
        Min = 0.1,
        SmallestStep = 0.5,
        ValueText = "By how much does this {0} reduce recoil?",
        HighestText = "Which {0} reduces recoil the most?",
        LowestText = "Which {0} reduces recoil the least?"
    };
}
