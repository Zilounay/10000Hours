namespace TenThousandHours.Questions.Sources;

/// <summary>Damage and penetration. Never recoil or accuracy (rework plan, "Question wording" and T21).</summary>
internal sealed class AmmoSource : IQuestionSource
{
    public string Category => "ammo";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
    [
        StatQuestions.CreateGroup(
            catalog,
            "ammo",
            [
                new StatRule("damage", "damage", ItemTypes.Bullets) { Min = 1 },
                new StatRule("damage", "damage per pellet", [ItemTypes.Buckshot]) { Min = 1 }
            ],
            [new StatRule("penetration", "penetration", [.. ItemTypes.Bullets, ItemTypes.Buckshot]) { Min = 0 }])
    ];
}
