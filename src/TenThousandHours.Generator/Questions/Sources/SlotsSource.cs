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
    /// A group with fewer different items gets no turn of its own: the groups take equal turns, so a pool of 9
    /// (the secure containers) would repeat the same few questions all day. Counted after merging colour variants.
    /// The secure containers then get a quarter of the cases' turns instead.
    /// </summary>
    internal const int MinGroupPool = 15;

    private const string Cases = "cases";
    private const string SecureContainers = "secure containers";

    private static readonly (string Name, string Type)[] Groups =
    [
        ("backpacks", ItemTypes.Backpack),
        ("chest rigs", ItemTypes.ChestRig),
        ("armored chest rigs", ItemTypes.ArmoredChestRig),
        (Cases, ItemTypes.Container),
        (SecureContainers, ItemTypes.SecureContainer)
    ];

    public string Category => "slots";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog)
    {
        var all = Groups.Select(group => CreateGroup(catalog, group.Name, group.Type)).ToArray();
        var secure = all.Single(group => group.Group.Name == SecureContainers);
        return all
            .Where(group => group.PoolSize >= MinGroupPool)
            .Select(group => group.Group.Name == Cases && secure.PoolSize < MinGroupPool
                ? group.Group with { Kinds = ShareTurns(group.Group.Kinds, secure.Group.Kinds) }
                : group.Group)
            .ToArray();
    }

    /// <summary>
    /// Three turns for the cases, then one for the secure containers. Only the turns are shared: a kind still asks
    /// about, and compares, its own items.
    /// </summary>
    private static QuestionKind[] ShareTurns(IReadOnlyList<QuestionKind> cases, IReadOnlyList<QuestionKind> secure) =>
        secure
            .SelectMany((kind, index) => Enumerable
                .Range(index * 3, 3)
                .Select(turn => cases[turn % cases.Count])
                .Append(kind))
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
