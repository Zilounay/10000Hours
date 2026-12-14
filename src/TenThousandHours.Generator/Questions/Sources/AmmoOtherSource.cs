namespace TenThousandHours.Questions.Sources;

/// <summary>Velocity, armor damage, bleed chance and fragmentation of ammunition. Never its recoil.</summary>
internal sealed class AmmoOtherSource : IQuestionSource
{
    private static readonly string[] Ammo = [.. ItemTypes.Bullets, ItemTypes.Buckshot];

    public string Category => "ammo-other";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
    [
        StatQuestions.CreateGroup(
            catalog,
            "velocity",
            [new StatRule("bullet_velocity", "bullet velocity", Ammo) { Unit = "m/s", Min = 1, Decimals = 0 }]),
        StatQuestions.CreateGroup(
            catalog,
            "armor damage",
            [new StatRule("armor_damage", "armor damage", Ammo) { Min = 1 }]),
        StatQuestions.CreateGroup(
            catalog,
            "bleed chance",
            [new StatRule("h_bleed_chance", "heavy bleed chance", Ammo) { Unit = "%", Min = 1 }],
            [new StatRule("l_bleed_chance", "light bleed chance", Ammo) { Unit = "%", Min = 1 }]),
        StatQuestions.CreateGroup(
            catalog,
            "fragmentation",
            [new StatRule("fragmentation", "fragmentation chance", Ammo) { Unit = "%", Min = 1, Max = 100 }])
    ];
}
