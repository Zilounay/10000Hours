namespace TenThousandHours.Questions.Sources;

/// <summary>
/// Meds, food and grenades. Six groups take equal turns (so the six medkits get as many questions as the 46
/// foods and drinks, and one medkit is asked about often): medkits, bandages and surgical kits, painkillers,
/// injectors, food and drink, grenades. Only items of one group are ever compared. The numbers come from the wiki
/// (use time, fuze time, contusion radius) or the feed (everything else: <see cref="SupplyStats"/>); a value where the
/// two disagree is not asked.
/// </summary>
internal sealed class SuppliesSource : IQuestionSource
{
    // Items whose feed value differs from the wiki's: left out of the question about that value (reported in T26).
    private static readonly string[] DisputedProvisions = ["Bottle of YMXC water"];
    private static readonly string[] DisputedFuze = ["RDG-2B smoke grenade"];

    public string Category => "supplies";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
    [
        Medkits(catalog),
        FirstAid(catalog),
        Painkillers(catalog),
        Injectors(catalog),
        FoodAndDrink(catalog),
        Grenades(catalog)
    ];

    private static QuestionGroup Medkits(QuestionCatalog catalog)
    {
        string[] medkit = [ItemTypes.Medkit];
        var group = StatQuestions.CreateGroup(
            catalog,
            "medkits",
            [
                new StatRule(SupplyStats.MedkitHp, "total HP", medkit)
                {
                    Min = 1,
                    OnlyExistingValues = true,
                    ValueText = "How much HP does this medkit have in total?",
                    HighestText = "Which medkit has the most HP in total?",
                    LowestText = "Which medkit has the least HP in total?"
                }
            ],
            [
                new StatRule(SupplyStats.MedkitMaxHeal, "max heal per use", medkit)
                {
                    Min = 1,
                    OnlyExistingValues = true,
                    ValueText = "How much HP can this medkit heal per use at most?",
                    HighestText = "Which medkit can heal the most HP per use?",
                    LowestText = "Which medkit can heal the least HP per use?"
                }
            ],
            [UseTime(medkit, "use")],
            [
                new StatRule(SupplyStats.HpCostLightBleed, "HP cost to stop a light bleed", medkit)
                {
                    Min = 1,
                    OnlyExistingValues = true,
                    AnswerGap = 0.02,
                    ValueText = "How much HP does it cost to stop a light bleed with this medkit?",
                    HighestText = "Which medkit costs the most HP to stop a light bleed?",
                    LowestText = "Which medkit costs the least HP to stop a light bleed?"
                }
            ],
            [
                new StatRule(SupplyStats.HpCostHeavyBleed, "HP cost to stop a heavy bleed", medkit)
                {
                    Min = 1,
                    OnlyExistingValues = true,
                    AnswerGap = 0.02,
                    ValueText = "How much HP does it cost to stop a heavy bleed with this medkit?",
                    HighestText = "Which medkit costs the most HP to stop a heavy bleed?",
                    LowestText = "Which medkit costs the least HP to stop a heavy bleed?"
                }
            ]);

        // Four medkits stop a heavy bleed and two do not, so "which can" has no single right answer: ask "cannot".
        var medkits = catalog.Items.Where(item => item.Type == ItemTypes.Medkit).ToArray();
        return Append(group, SupplyKinds.CreateFlag(
            "medkits: cannot stop a heavy bleed",
            medkits,
            item => SupplyStats.ReadCures(item) is null ? null : SupplyStats.HasCure(item, SupplyStats.HeavyBleeding),
            askFor: false,
            "Which medkit can NOT stop a heavy bleed?",
            item => SupplyStats.HasCure(item, SupplyStats.HeavyBleeding)
                ? "Can stop a heavy bleed"
                : "Cannot stop a heavy bleed"));
    }

    private static QuestionGroup FirstAid(QuestionCatalog catalog)
    {
        string[] treatment = [ItemTypes.InjuryTreatment];
        var group = StatQuestions.CreateGroup(
            catalog,
            "bandages and surgical kits",
            [
                new StatRule(SupplyStats.Uses, "uses", treatment)
                {
                    Min = 1,
                    OnlyExistingValues = true,
                    NounOf = FirstAidNoun,
                    ComparisonNoun = "medical item",
                    ValueText = "How many uses does this {0} have?",
                    HighestText = "Which {0} has the most uses?",
                    LowestText = "Which {0} has the fewest uses?"
                }
            ],
            // A surgical kit takes 16 and 20 s: with the bandages it would always be the longest.
            [UseTime(treatment, "use") with
            {
                Include = item => !IsSurgicalKit(item),
                NounOf = FirstAidNoun,
                ComparisonNoun = "medical item",
                // The real values are 2, 3 and 5 s: a made-up wrong answer stays near them.
                Max = 6
            }]);
        var items = catalog.Items.Where(item => item.Type == ItemTypes.InjuryTreatment).ToArray();
        return Append(group, SupplyKinds.CreateTreats(
            "bandages and surgical kits: what it treats",
            items,
            // A splint fixes fractures: its name says it.
            item => item.Name.Contains("splint", StringComparison.OrdinalIgnoreCase),
            FirstAidNoun));
    }

    private static QuestionGroup Painkillers(QuestionCatalog catalog)
    {
        string[] painkillers = ItemTypes.Painkillers;
        // Pills and balms are one pool: three pills against two balms is too small to compare apart.
        static string Pool(QuizItem item) => "painkiller";
        var group = StatQuestions.CreateGroup(
            catalog,
            "painkillers",
            [
                new StatRule(SupplyStats.Uses, "uses", painkillers)
                {
                    Min = 1,
                    PoolOf = Pool,
                    OnlyExistingValues = true,
                    ValueText = "How many uses does this painkiller have?",
                    HighestText = "Which painkiller has the most uses?",
                    LowestText = "Which painkiller has the fewest uses?"
                }
            ],
            [UseTime(painkillers, "use") with { PoolOf = Pool, OnlyExistingValues = true }],
            [
                new StatRule(SupplyStats.PainkillerEnergy, "energy change", painkillers)
                {
                    PoolOf = Pool,
                    Signed = true,
                    Min = -40,
                    Max = 40,
                    SmallestStep = 3,
                    OnlyExistingValues = true,
                    ValueText = "How much does this painkiller change your energy?",
                    HighestText = "Which painkiller drains the least energy?",
                    LowestText = "Which painkiller drains the most energy?"
                }
            ],
            [
                new StatRule(SupplyStats.PainkillerHydration, "hydration change", painkillers)
                {
                    PoolOf = Pool,
                    Signed = true,
                    Min = -40,
                    Max = 40,
                    SmallestStep = 3,
                    OnlyExistingValues = true,
                    ValueText = "How much does this painkiller change your hydration?",
                    HighestText = "Which painkiller drains the least hydration?",
                    LowestText = "Which painkiller drains the most hydration?"
                }
            ]);
        var items = catalog.Items.Where(item => painkillers.Contains(item.Type)).ToArray();
        return Append(group, SupplyKinds.CreateFlag(
            "painkillers: also treats contusion",
            items,
            item => SupplyStats.ReadCures(item) is null ? null : SupplyStats.HasCure(item, SupplyStats.Contusion),
            askFor: true,
            "Which painkiller also treats contusion?",
            item => SupplyStats.HasCure(item, SupplyStats.Contusion) ? "Treats contusion" : "Does not treat contusion"));
    }

    private static QuestionGroup Injectors(QuestionCatalog catalog)
    {
        var injectors = catalog.Items
            .Where(item => item.Type == ItemTypes.Injector)
            .Select(StimEffects.Read)
            .OfType<Injector>()
            .ToArray();
        return new QuestionGroup(
            "injectors",
            [
                SupplyKinds.CreateWhichInjector(injectors),
                SupplyKinds.CreateWhatItDoes(injectors, sideEffects: false),
                SupplyKinds.CreateWhatItDoes(injectors, sideEffects: true)
            ]);
    }

    private static QuestionGroup FoodAndDrink(QuestionCatalog catalog) =>
        StatQuestions.CreateGroup(
            catalog,
            "food and drink",
            [
                new StatRule(SupplyStats.FoodEnergy, "energy", ItemTypes.Provisions)
                {
                    Include = item => !DisputedProvisions.Contains(item.Name),
                    Min = 0,
                    Max = 100,
                    SmallestStep = 5,
                    OnlyExistingValues = true,
                    ValueText = "How much energy does this {0} give you?",
                    HighestText = "Which {0} gives the most energy?",
                    LowestText = "Which {0} gives the least energy?"
                }
            ],
            [
                // Most food dehydrates a little: for food "the most hydration" would be a number below 0.
                new StatRule(SupplyStats.FoodHydration, "hydration change", [ItemTypes.Food])
                {
                    Include = item => !DisputedProvisions.Contains(item.Name),
                    Signed = true,
                    Min = -100,
                    Max = 100,
                    SmallestStep = 5,
                    OnlyExistingValues = true,
                    ValueText = "How much does this {0} change your hydration?",
                    HighestText = "Which {0} dehydrates you the least?",
                    LowestText = "Which {0} dehydrates you the most?"
                },
                new StatRule(SupplyStats.FoodHydration, "hydration change", [ItemTypes.Drink])
                {
                    Include = item => !DisputedProvisions.Contains(item.Name),
                    Signed = true,
                    Min = -100,
                    Max = 100,
                    SmallestStep = 5,
                    OnlyExistingValues = true,
                    ValueText = "How much does this {0} change your hydration?",
                    HighestText = "Which {0} gives the most hydration?",
                    LowestText = "Which {0} dehydrates you the most?"
                }
            ],
            [UseTime(ItemTypes.Provisions, "consume") with { OnlyExistingValues = true }]);

    private static QuestionGroup Grenades(QuestionCatalog catalog)
    {
        // One pool for every kind of grenade: two stun grenades or three smoke grenades are too few to compare apart.
        static string Pool(QuizItem item) => "grenade";
        static string Noun(QuizItem item) => "grenade";
        static StatRule Grenade(StatRule rule) => rule with
        {
            PoolOf = Pool,
            NounOf = Noun,
            ComparisonNoun = "grenade",
            MergeVariants = true,
            OnlyExistingValues = true
        };

        return StatQuestions.CreateGroup(
            catalog,
            "grenades",
            [
                Grenade(new StatRule("explosion_delay", "fuze time", ItemTypes.Grenades)
                {
                    Unit = "s",
                    Min = 0.5,
                    SmallestStep = 0.5,
                    // "F-1 hand grenade (Reduced delay)" says its fuze in the name.
                    Include = item => !ShowsDelay(item) && !DisputedFuze.Contains(item.Name),
                    ValueText = "What is the fuze time of this grenade?",
                    HighestText = "Which grenade has the longest fuze time?",
                    LowestText = "Which grenade has the shortest fuze time?"
                })
            ],
            [
                Grenade(new StatRule("concussion_distance", "contusion radius", ItemTypes.Grenades)
                {
                    Unit = "m",
                    Min = 1,
                    ValueText = "What is the contusion radius of this grenade?",
                    HighestText = "Which grenade has the largest contusion radius?",
                    LowestText = "Which grenade has the smallest contusion radius?"
                })
            ],
            [
                Grenade(new StatRule(SupplyStats.Fragments, "fragments", ItemTypes.Grenades)
                {
                    Min = 1,
                    ValueText = "How many fragments does this grenade release?",
                    HighestText = "Which grenade releases the most fragments?",
                    LowestText = "Which grenade releases the fewest fragments?"
                })
            ],
            [
                Grenade(new StatRule(SupplyStats.ExplosionRadius, "explosion radius", ItemTypes.Grenades)
                {
                    Unit = "m",
                    Min = 1,
                    ValueText = "What is the explosion radius of this grenade?",
                    HighestText = "Which grenade has the largest explosion radius?",
                    LowestText = "Which grenade has the smallest explosion radius?"
                })
            ]);
    }

    private static StatRule UseTime(string[] types, string verb) => new("use_time", "use time", types)
    {
        Unit = "s",
        Min = 1,
        ValueText = $"How long does it take to {verb} this {{0}}?",
        HighestText = $"Which {{0}} takes the longest to {verb}?",
        LowestText = $"Which {{0}} is the fastest to {verb}?"
    };

    private static QuestionGroup Append(QuestionGroup group, QuestionKind kind) =>
        group with { Kinds = [.. group.Kinds, kind] };

    private static bool IsSurgicalKit(QuizItem item) =>
        item.Name.Contains("surgical kit", StringComparison.OrdinalIgnoreCase);

    private static bool ShowsDelay(QuizItem item) =>
        new[] { item.Name, item.ShortName, item.FeedShortName }
            .Any(name => name is not null && name.Contains("delay", StringComparison.OrdinalIgnoreCase));

    private static string FirstAidNoun(QuizItem item)
    {
        var name = item.Name.ToLowerInvariant();
        return name.Contains("surgical kit") ? "surgical kit"
            : name.Contains("bandage") ? "bandage"
            : name.Contains("splint") ? "splint"
            : name.Contains("tourniquet") ? "tourniquet"
            : name.Contains("applicator") ? "applicator"
            : "medical item";
    }
}
