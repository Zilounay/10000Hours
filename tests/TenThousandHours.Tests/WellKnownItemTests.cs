using TenThousandHours.Data;
using TenThousandHours.Questions;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>Questions prefer items that players know (T25).</summary>
public sealed class WellKnownItemTests
{
    private const PopularityTier K = PopularityTier.Known;
    private const PopularityTier F = PopularityTier.Familiar;
    private const PopularityTier O = PopularityTier.Obscure;

    private static QuizItem Item(
        long id,
        PopularityTier tier,
        string type = "Round",
        string? name = null,
        (string Key, double Value)[]? numbers = null,
        (string Key, string Value)[]? texts = null) =>
        new(
            id,
            // Letters only: a number in a name can show an answer.
            name ?? $"{type} {Letters(id)}",
            null,
            type,
            true,
            (numbers ?? []).ToDictionary(pair => pair.Key, pair => pair.Value),
            (texts ?? []).ToDictionary(pair => pair.Key, pair => pair.Value),
            Tier: tier);

    private static string Letters(long id) =>
        string.Concat(id.ToString(System.Globalization.CultureInfo.InvariantCulture).Select(digit => (char)('A' + digit - '0')));

    private static string TiersOf(IEnumerable<QuizItem> items) =>
        string.Concat(items.Select(item => item.Tier.ToString()[0]).OrderBy(letter => "KFO".IndexOf(letter)));

    // ---- The four answers ----

    [Theory]
    // The rule: at least two known, at most one obscure.
    [InlineData(O, "KKKFFFOOO", 2, 1)]
    [InlineData(F, "KKFFFOOO", 2, 1)]
    [InlineData(K, "KOOFOOO", 2, 1)]
    // Relaxed only as far as the pool needs it.
    [InlineData(F, "KFFOOO", 1, 1)]
    [InlineData(F, "FFFOOO", 0, 1)]
    [InlineData(K, "FOOO", 1, 2)]
    [InlineData(O, "FFOOO", 0, 2)]
    [InlineData(O, "FOOO", 0, 3)]
    [InlineData(O, "OOO", 0, 4)]
    public void The_answers_hold_known_items_as_far_as_the_pool_allows(
        PopularityTier subject, string pool, int minKnown, int maxObscure)
    {
        var given = Item(1, subject);
        var candidates = pool
            .Select((letter, index) => Item(index + 2, letter == 'K' ? K : letter == 'F' ? F : O))
            .ToArray();
        for (var seed = 0; seed < 50; seed++)
        {
            var shuffled = candidates.ToArray();
            QuestionAnswers.Shuffle(shuffled, new Random(seed));
            var picked = AnswerPicker.Fill([given], [shuffled, shuffled, shuffled], item => item);
            Assert.NotNull(picked);
            Assert.Equal(3, picked.Distinct().Count());
            var tiers = TiersOf(picked.Append(given));
            Assert.True(tiers.Count(letter => letter == 'K') >= minKnown, tiers);
            Assert.True(tiers.Count(letter => letter == 'O') <= maxObscure, tiers);
        }
    }

    [Fact]
    public void Two_colour_variants_never_meet_also_when_that_leaves_no_question()
    {
        var black = Item(1, K, name: "Pack (Black)");
        var tan = Item(2, K, name: "Pack (Tan)");
        QuizItem[] others = [Item(3, O), Item(4, O)];
        Assert.Null(AnswerPicker.Fill([black], [[tan, .. others], [tan, .. others], [tan, .. others]], item => item));

        QuizItem[] enough = [tan, .. others, Item(5, O)];
        var picked = AnswerPicker.Fill([black], [enough, enough, enough], item => item);
        Assert.DoesNotContain(tan, picked!);
    }

    [Fact]
    public void A_comparison_looks_further_away_for_known_items_but_keeps_the_values_apart()
    {
        // Known items only far from the subject (value 100); the near ones are obscure.
        var pool = Enumerable.Range(1, 40)
            .Select(step => Item(step, step >= 30 ? K : O, numbers: [("v", 100 + step * 10)]))
            .ToArray();
        var subject = Item(99, F, numbers: [("v", 100)]);
        for (var seed = 0; seed < 50; seed++)
        {
            var options = QuestionAnswers.PickComparison(subject, pool, item => item.Numbers["v"], item => item, new Random(seed));
            Assert.NotNull(options);
            Assert.Same(subject, options[0]);
            var tiers = TiersOf(options);
            Assert.True(tiers.Count(letter => letter == 'K') >= 2 && tiers.Count(letter => letter == 'O') <= 1, tiers);
            var values = options.Select(option => option.Numbers["v"]).Order().ToArray();
            Assert.All(values.Zip(values.Skip(1)), pair => Assert.True(pair.Second - pair.First >= 0.05 * pair.Second));
        }
    }

    [Fact]
    public void A_comparison_stays_near_the_subject_when_the_known_items_are_near()
    {
        var pool = Enumerable.Range(1, 40).Select(step => Item(step, K, numbers: [("v", 100 + step * 10)])).ToArray();
        for (var seed = 0; seed < 50; seed++)
        {
            var options = QuestionAnswers.PickComparison(
                Item(99, K, numbers: [("v", 100)]), pool, item => item.Numbers["v"], item => item, new Random(seed));
            Assert.All(options!, option => Assert.InRange(option.Numbers["v"], 100, 170));
        }
    }

    [Fact]
    public void A_small_pool_of_only_obscure_items_still_gets_its_question()
    {
        QuizItem[] pool = [.. Enumerable.Range(1, 4).Select(id => Item(id, O, numbers: [("v", id)]))];
        Assert.Equal(4, QuestionAnswers.PickComparison(pool[0], pool, item => item.Numbers["v"], item => item, new Random(1))!.Count);
    }

    [Fact]
    public void A_pool_of_obscure_items_is_left_out_when_the_kind_has_a_better_one()
    {
        QuizItem[] slides = [.. Enumerable.Range(1, 9).Select(id => Item(id, id < 3 ? K : O, "Slide"))];
        QuizItem[] sights = [.. Enumerable.Range(11, 9).Select(id => Item(id, id < 14 ? F : O, "Reflex sight"))];
        Assert.Equal([sights], AnswerPicker.WithoutObscurePools<QuizItem[], QuizItem>([slides, sights], item => item));
        Assert.Equal([slides], AnswerPicker.WithoutObscurePools<QuizItem[], QuizItem>([slides], item => item));
        // Three known items with one value cannot be compared.
        Assert.Equal([slides, sights], AnswerPicker.WithoutObscurePools<QuizItem[], QuizItem>([slides, sights], item => item, _ => 1));
    }

    [Fact]
    public void The_export_counts_the_questions_with_known_and_with_only_obscure_items()
    {
        // The page ID says the tier: 1 known, 2 familiar, 3 obscure.
        static GeneratedQuizQuestion Ask(params long?[] ids) =>
            new("Which?", [.. ids.Select(id => new QuizAnswerOption("Answer", id))], 0);
        var mix = AnswerMix.Count(
            [Ask(1, 1, 2, 3), Ask(1, 1, 1, 1), Ask(1, 2, 2, 3), Ask(3, 3, 3, 3), Ask(null, null, null, null), null],
            id => id == 1 ? K : id == 2 ? F : O);
        Assert.Equal(new AnswerMix(Questions: 4, AtLeastTwoKnown: 2, FourObscure: 1), mix);
    }

    // ---- The subject of a question about one item ----

    [Fact]
    public void One_question_in_fifteen_is_about_an_obscure_item_and_nothing_comes_back_early()
    {
        var walk = new PoolWalk(common: 60, obscure: 40);
        Assert.Equal(100, walk.Size);
        var subjects = Enumerable.Range(0, 15 * 400).Select(step => walk.SubjectAt(step, 0, 0, 1)).ToArray();
        for (var block = 0; block < 400; block++)
        {
            Assert.Single(subjects.Skip(block * 15).Take(15), subject => subject >= 60);
        }

        AssertNoEarlyRepeat(subjects.Where(subject => subject < 60).ToArray(), 60);
        AssertNoEarlyRepeat(subjects.Where(subject => subject >= 60).ToArray(), 40);
    }

    [Theory]
    // Few known items: the obscure ones take the turns that would repeat them within fifteen.
    [InlineData(3, 30, 3)]
    [InlineData(14, 30, 14)]
    [InlineData(15, 30, 14)]
    public void A_small_known_part_is_not_asked_all_day(int common, int obscure, int commonPerBlock)
    {
        var walk = new PoolWalk(common, obscure);
        var subjects = Enumerable.Range(0, 15 * 100).Select(step => walk.SubjectAt(step, 0, 0, 1)).ToArray();
        Assert.Equal(commonPerBlock * 100, subjects.Count(subject => subject < common));
        AssertNoEarlyRepeat(subjects.Where(subject => subject < common).ToArray(), common);
        AssertNoEarlyRepeat(subjects.Where(subject => subject >= common).ToArray(), obscure);
    }

    [Theory]
    [InlineData(6, 0)]
    [InlineData(0, 9)]
    [InlineData(4, 3)]
    [InlineData(100, 2)]
    public void A_pool_with_few_obscure_items_or_nothing_else_is_walked_as_one(int common, int obscure)
    {
        var walk = new PoolWalk(common, obscure);
        Assert.True(walk.IsPlain);
        AssertNoEarlyRepeat(
            Enumerable.Range(0, 500).Select(step => walk.SubjectAt(step, 0, 1, 3)).ToArray(), common + obscure);
    }

    [Theory]
    [InlineData(60, 40)]
    [InlineData(3, 30)]
    [InlineData(6, 0)]
    public void The_other_attempts_go_through_the_whole_pool_with_the_known_ones_first(int common, int obscure)
    {
        var walk = new PoolWalk(common, obscure);
        for (var step = 0; step < 40; step++)
        {
            var attempts = Enumerable.Range(1, walk.Size).Select(attempt => walk.SubjectAt(step, attempt, 1, 4)).ToArray();
            Assert.Equal(Enumerable.Range(0, walk.Size), attempts.Order());
            Assert.All(attempts.Take(common), subject => Assert.True(subject < common));
        }
    }

    private static void AssertNoEarlyRepeat(int[] subjects, int size)
    {
        for (var start = 0; start + size <= subjects.Length; start++)
        {
            Assert.Equal(size, subjects.Skip(start).Take(size).Distinct().Count());
        }
    }

    // ---- Every source ----

    private static readonly string[] Types =
    [
        .. ItemTypes.Guns, .. ItemTypes.Bullets, ItemTypes.Buckshot, .. ItemTypes.Foregrips, .. ItemTypes.Stocks,
        .. ItemTypes.PistolGrips, .. ItemTypes.MuzzleDevices, .. ItemTypes.HardArmor, .. ItemTypes.PlateCarriers,
        .. ItemTypes.SlotHolders, .. ItemTypes.Meds, .. ItemTypes.Provisions, .. ItemTypes.Grenades, ItemTypes.Magazine,
        "Electronics"
    ];

    private static readonly string[] Stats =
    [
        "damage", "penetration", "bullet_velocity", "armor_damage", "ergonomics", "weight", "loot_xp", "durability",
        "range", "use_time", "explosion_delay", "concussion_distance", SlotCapacity.FeedStatKey, SupplyStats.MedkitHp,
        SupplyStats.MedkitMaxHeal, SupplyStats.Uses, SupplyStats.FoodEnergy, SupplyStats.FoodHydration,
        SupplyStats.Fragments, SupplyStats.ExplosionRadius
    ];

    /// <summary>Eighteen items of every type: six known, six familiar, six obscure, all with different values.</summary>
    private static QuestionCatalog CreateCatalog(IEnumerable<string> types)
    {
        var items = new List<QuizItem>();
        foreach (var type in types)
        {
            for (var index = 0; index < 18; index++)
            {
                items.Add(Item(
                    1_000 + items.Count,
                    (PopularityTier)(index % 3),
                    type,
                    numbers: [.. Stats.Select((stat, offset) => (stat, 10.0 + (index * 5 + offset) % 18 * 7))],
                    texts: [("ricochetchance", index % 2 == 0 ? "High" : "Low"), ("caliber", index % 2 == 0 ? "9x19mm" : "5.56x45mm")]));
            }
        }

        var offers = items
            .SelectMany((item, index) => new[] { "Mechanic", "Jaeger" }.SelectMany(trader => new[]
            {
                new TraderOffer(item, trader, true, 1_000 + index * 137, "RUB", 1_000 + index * 137),
                new TraderOffer(item, trader, false, 500 + index * 61 + trader.Length, "RUB", 500 + index * 61 + trader.Length)
            }))
            .ToArray();
        return new QuestionCatalog(items, offers)
        {
            Quests =
            [
                .. Enumerable.Range(0, 60).Select(index => new QuizQuest(
                    $"q{index}", $"Quest {Letters(index)}", "Prapor", null, null, [], [],
                    [items[index * 7 % items.Count].PageId], []))
            ]
        };
    }

    [Fact]
    public void Every_source_follows_the_rules_for_four_items_and_for_one_subject()
    {
        var catalog = CreateCatalog(Types.Distinct());
        var tiers = catalog.Items.ToDictionary(item => item.PageId, item => item.Tier);
        var comparisons = new HashSet<string>();
        var singles = new HashSet<string>();
        foreach (var source in QuestionSources.All)
        {
            foreach (var kind in source.CreateGroups(catalog).SelectMany(group => group.Kinds).Where(kind => kind.PoolSize > 0))
            {
                var about = new List<PopularityTier>();
                for (var step = 0; step < 15 * 4; step++)
                {
                    if (kind.Ask(kind.SubjectAt(step, 0, 0, 1), new Random(step)) is not { } question)
                    {
                        continue;
                    }

                    if (question.Answers.All(answer => answer.ItemPageId is not null))
                    {
                        comparisons.Add(source.Category);
                        var mix = question.Answers.Select(answer => tiers[answer.ItemPageId!.Value]).ToArray();
                        Assert.True(
                            mix.Count(tier => tier == K) >= 2 && mix.Count(tier => tier == O) <= 1,
                            $"{source.Category} / {kind.Name}: {question.Question} {string.Join(' ', mix)}");
                    }
                    else if (question.QuestionItemPageId is { } subject)
                    {
                        singles.Add(source.Category);
                        about.Add(tiers[subject]);
                    }
                }

                // 4 of 60; pools with fewer than 14 recognizable subjects ask about more of them.
                var recognizable = kind.PoolSize * 2 / 3;
                Assert.True(
                    recognizable < 14 || about.Count(tier => tier == O) <= 4,
                    $"{source.Category} / {kind.Name}: {about.Count(tier => tier == O)} obscure of {about.Count}");
            }
        }

        Assert.Superset(
            new HashSet<string> { "ammo", "parts", "armor", "weapons", "slots", "supplies", "weight", "loot-xp", "trader-buys", "trader-sells", "quests" },
            comparisons);
        Assert.Superset(
            new HashSet<string> { "ammo", "parts", "armor", "weapons", "slots", "supplies", "weight", "loot-xp", "trader-buys", "trader-sells", "caliber" },
            singles);
    }

    // ---- Types that are never used ----

    [Theory]
    [InlineData("Quest item", true)]
    [InlineData("Quest Item", true)]
    [InlineData("Note", true)]
    [InlineData("Audio tape", true)]
    [InlineData("Poster", true)]
    [InlineData("Weapon camouflage", true)]
    [InlineData("Armband", true)]
    [InlineData("Vanity helmet mod", true)]
    [InlineData("Extraction intel", true)]
    [InlineData("BattlePass documents", true)]
    [InlineData("Loot Container", true)]
    [InlineData("Event Reward Loot Container", true)]
    [InlineData("Reward Loot Container", true)]
    [InlineData("Pickupable Event Loot Container", true)]
    [InlineData("Pickupable Loot Container", true)]
    // The cases and secure containers of the slot questions stay.
    [InlineData("Container", false)]
    [InlineData("Secure container", false)]
    [InlineData("Helmet", false)]
    [InlineData("Info item", false)]
    [InlineData("Other", false)]
    public void The_types_that_are_never_used(string type, bool expected) =>
        Assert.Equal(expected, PageSkipRules.IsNeverUsedType(type));

    [Fact]
    public async Task An_item_of_a_never_used_type_is_in_no_question_also_not_as_an_offer_or_a_reward()
    {
        await using var database = new TestCatalog();
        var poster = database.Add("Poster", "Girl poster", ("weight", 1));
        var crate = database.Add("Loot Container", "Toolbox", ("weight", 5));
        var itemCase = database.Add("Container", "Item case", ("weight", 3));
        itemCase.PopularityTier = PopularityTier.Known;
        database.Add("Container", "New case", ("weight", 4));
        database.AddOffer(poster, "Ragman", playerBuys: true, price: 100);
        database.AddOffer(itemCase, "Ragman", playerBuys: true, price: 100);
        database.AddFeedQuest(new FeedQuest
        {
            TaskId = "q1",
            Name = "Decoration",
            TraderName = "Ragman",
            RewardItemPageIdsJson = $"[{poster.PageId},{crate.PageId},{itemCase.PageId}]"
        });
        await database.SaveAsync(TestContext.Current.CancellationToken);

        var catalog = await QuestionCatalog.LoadAsync(database);
        Assert.Equal(["Item case", "New case"], catalog.Items.Select(item => item.Name));
        // A case that was never judged counts as familiar.
        Assert.Equal([K, F], catalog.Items.Select(item => item.Tier));
        Assert.Equal("Item case", Assert.Single(catalog.Offers).Item.Name);
        // The rewards of a quest are looked up in the loaded items.
        var quest = Assert.Single(Questions.Sources.QuestData.Create(catalog).Entries);
        Assert.Equal([itemCase.PageId], quest.RewardItems);
    }
}
