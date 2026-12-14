namespace TenThousandHours.Questions.Sources;

/// <summary>
/// The slots inside backpacks, chest rigs, armored chest rigs, cases and secure containers. The groups are never
/// mixed: a case has ten times the slots of a rig. The value is the feed's capacity when there is one, else the wiki
/// text (see <see cref="SlotCapacity"/>). Colour variants are one item, and an item whose name or tile shows the
/// number is skipped.
/// </summary>
internal sealed class SlotsSource : IQuestionSource
{
    /// <summary>
    /// A group with fewer different items gets no group of its own: the groups take equal turns, so a pool of 8
    /// (the secure containers) would repeat the same few questions all day. Counted after merging colour variants.
    /// </summary>
    internal const int MinGroupPool = 15;

    private static readonly (string Name, string Type)[] Groups =
    [
        ("backpacks", ItemTypes.Backpack),
        ("chest rigs", ItemTypes.ChestRig),
        ("armored chest rigs", ItemTypes.ArmoredChestRig),
        ("cases", ItemTypes.Container),
        ("secure containers", ItemTypes.SecureContainer)
    ];

    public string Category => "slots";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
        Groups
            .Select(group => CreateGroup(catalog, group.Name, group.Type))
            .Where(group => group.PoolSize >= MinGroupPool)
            .Select(group => group.Group)
            .ToArray();

    /// <summary>The pool of each group (before the minimum is applied), for checks and reports.</summary>
    internal static IReadOnlyDictionary<string, int> PoolSizes(QuestionCatalog catalog) =>
        Groups.ToDictionary(group => group.Name, group => CreateGroup(catalog, group.Name, group.Type).PoolSize);

    private static (QuestionGroup Group, int PoolSize) CreateGroup(QuestionCatalog catalog, string name, string type)
    {
        var group = StatQuestions.CreateGroup(
            catalog,
            name,
            [
                new StatRule(SlotCapacity.FeedStatKey, "slots", [type])
                {
                    Min = 1,
                    ValueOf = SlotCapacity.Read,
                    MergeVariants = true,
                    CheckShortNames = true,
                    OnlyExistingValues = true,
                    ValueText = "How many slots does this {0} have?",
                    HighestText = "Which {0} has the most slots?",
                    LowestText = "Which {0} has the fewest slots?"
                }
            ]);
        return (group, group.Kinds.Max(kind => kind.PoolSize));
    }
}
