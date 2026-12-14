using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TenThousandHours.Data;
using TenThousandHours.Questions;
using TenThousandHours.Questions.Sources;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>Meds, food and grenades (T26): one source, six groups.</summary>
public sealed class SupplyQuestionTests : IAsyncLifetime
{
    private const long FirstRound = 496_000L * RoundExporter.RoundsPerHour;

    private readonly TestCatalog _catalog = new();
    private QuestionCatalog _questions = null!;
    private IReadOnlyList<QuestionGroup> _groups = [];

    private static string Json(params string[] values) => JsonSerializer.Serialize(values);

    private static string Effect(string type, double value, double seconds, string? skill = null, double chance = 1) =>
        JsonSerializer.Serialize(new { chance, delay = 1, duration = seconds, value, percent = false, type, skill });

    private static string Effects(params string[] effects) => "[" + string.Join(",", effects) + "]";

    private void Medkit(string name, double hp, double heal, double? light, double? heavy, string[] cures, int useTime)
    {
        var item = _catalog.Add("Medkit", name, ("use_time", useTime));
        _catalog.AddFeedValue(item, SupplyStats.MedkitHp, hp);
        _catalog.AddFeedValue(item, SupplyStats.MedkitMaxHeal, heal);
        if (light is { } l)
        {
            _catalog.AddFeedValue(item, SupplyStats.HpCostLightBleed, l);
        }

        if (heavy is { } h)
        {
            _catalog.AddFeedValue(item, SupplyStats.HpCostHeavyBleed, h);
        }

        _catalog.AddFeedJson(item, SupplyStats.Cures, Json(cures));
    }

    private void Treatment(string name, double uses, int useTime, params string[] cures)
    {
        var item = _catalog.Add("Injury treatment", name, ("use_time", useTime));
        _catalog.AddFeedValue(item, SupplyStats.Uses, uses);
        _catalog.AddFeedJson(item, SupplyStats.Cures, Json(cures));
    }

    private void Painkiller(string type, string name, double uses, int useTime, double energy, double hydration, params string[] cures)
    {
        var item = _catalog.Add(type, name, ("use_time", useTime));
        _catalog.AddFeedValue(item, SupplyStats.Uses, uses);
        _catalog.AddFeedValue(item, SupplyStats.PainkillerEnergy, energy);
        _catalog.AddFeedValue(item, SupplyStats.PainkillerHydration, hydration);
        _catalog.AddFeedJson(item, SupplyStats.Cures, Json(cures));
    }

    private void Injector(string name, string[] cures, params string[] effects)
    {
        var item = _catalog.Add("Injector", name, ("use_time", 2));
        _catalog.AddFeedJson(item, SupplyStats.Cures, Json(cures));
        _catalog.AddFeedJson(item, SupplyStats.StimEffects, Effects(effects));
    }

    private void Provision(string type, string name, double energy, double hydration, int useTime)
    {
        var item = _catalog.Add(type, name, ("use_time", useTime));
        _catalog.AddFeedValue(item, SupplyStats.FoodEnergy, energy);
        _catalog.AddFeedValue(item, SupplyStats.FoodHydration, hydration);
    }

    private void Grenade(string type, string name, double fuze, double contusion, double? fragments, double? radius)
    {
        var item = _catalog.Add(type, name, ("explosion_delay", fuze), ("concussion_distance", contusion));
        if (fragments is { } f)
        {
            _catalog.AddFeedValue(item, SupplyStats.Fragments, f);
        }

        if (radius is { } r)
        {
            _catalog.AddFeedValue(item, SupplyStats.ExplosionRadius, r);
        }
    }

    public async ValueTask InitializeAsync()
    {
        string[] light = [SupplyStats.LightBleeding];
        string[] both = [SupplyStats.LightBleeding, SupplyStats.HeavyBleeding];
        Medkit("Medkit Alpha", 400, 85, 45, 175, both, 3);
        Medkit("Medkit Beta", 100, 50, null, null, [], 2);
        Medkit("Medkit Gamma", 220, 70, 50, null, light, 3);
        Medkit("Medkit Delta", 300, 50, 30, 210, both, 3);
        Medkit("Medkit Epsilon", 1800, 175, 40, 130, [.. both, SupplyStats.Fracture, SupplyStats.Contusion], 5);
        Medkit("Medkit Zeta", 410, 60, 35, 170, both, 3);

        Treatment("Aseptic bandage", 1, 2, SupplyStats.LightBleeding);
        Treatment("Army bandage", 2, 2, SupplyStats.LightBleeding);
        Treatment("Alu splint", 3, 3, SupplyStats.Fracture);
        Treatment("Tigz splint", 7, 3, SupplyStats.Fracture);
        Treatment("Esmarch tourniquet", 1, 5, SupplyStats.HeavyBleeding);
        Treatment("Applicator hemostatic", 3, 3, SupplyStats.HeavyBleeding);
        Treatment("Surgical kit small", 3, 16, SupplyStats.LostLimb);
        Treatment("Surgical kit large", 9, 20, SupplyStats.Fracture, SupplyStats.LostLimb);

        Painkiller("Pills", "Pills plain", 4, 3, 0, 0, SupplyStats.Pain);
        Painkiller("Pills", "Pills antibiotic", 1, 5, 5, -5, SupplyStats.Pain);
        Painkiller("Pills", "Pills strong", 8, 5, 0, -17, SupplyStats.Pain, SupplyStats.Contusion);
        Painkiller("Balm", "Balm soft", 3, 6, -9, -9, SupplyStats.Pain);
        Painkiller("Balm", "Balm star", 5, 7, -19, 0, SupplyStats.Pain, SupplyStats.Contusion);

        Injector(
            "Injector Strong", [SupplyStats.Pain],
            Effect("Skill", 20, 180, "Strength"), Effect("Skill", 20, 180, "Endurance"),
            Effect("Skill", -10, 60, "Endurance"), Effect("Skill", 20, 180, "Endurance"),
            Effect("HandsTremor", 0, 30), Effect("Mystery", 1, 30));
        Injector("Injector Bleed", [SupplyStats.LightBleeding, SupplyStats.HeavyBleeding],
            Effect("Skill", 20, 180, "Vitality"), Effect("Removeallbloodlosses", 0, 180),
            Effect("HydrationRate", -1.4, 40));
        Injector("Injector Stamina", [], Effect("MaxStamina", 30, 240), Effect("StaminaRate", 2, 240), Effect("Skill", -5, 60, "Strength"));
        Injector("Injector Antidote", [], Effect("Antidote", 0, 60), Effect("Skill", -5, 60, "Health"));
        Injector("Injector Cold", [], Effect("BodyTemperature", -7, 300), Effect("Pain", 0, 120));
        Injector("Injector Weight", [], Effect("WeightLimit", 0.5, 900, null), Effect("HealthRate", -0.1, 900));
        Injector("Injector Regen", [SupplyStats.Contusion], Effect("HealthRate", 6.5, 60), Effect("EnergyRate", -3, 20));
        Injector("Injector Cocktail", [], Effect("Skill", 10, 600, "Charisma", 0.25), Effect("Skill", 10, 600, "Intellect", 0.25));
        // No effects at all in the feed: asked about nothing, but still an injector.
        Injector("Injector Plain", [SupplyStats.Pain]);

        for (var i = 0; i < 8; i++)
        {
            Provision("Food", $"Food {(char)('A' + i)}", 10 + i * 9, -3 - i * 4, 2 + i % 4);
            Provision("Drink", $"Drink {(char)('A' + i)}", i * 5, i * 11 + (i == 7 ? -100 : 5), 3 + i % 3);
        }

        // The wiki says the opposite: left out.
        Provision("Drink", "Bottle of YMXC water", 30, 100, 3);

        Grenade("Fragmentation grenade", "Grenade Frag One", 3.5, 12, 90, 7);
        Grenade("Fragmentation grenade", "Grenade Frag Two", 5, 11, 75, 8);
        Grenade("Fragmentation grenade", "Grenade Frag Three", 3, 9, 100, 6);
        Grenade("Fragmentation grenade", "Grenade Frag Four", 2, 7, 35, 7);
        Grenade("Fragmentation grenade", "Grenade Frag Five", 4, 10, 70, 5);
        Grenade("Fragmentation grenade", "Grenade Frag One (Reduced delay)", 1.5, 12, 90, 7);
        Grenade("Stun grenade", "Grenade Stun One", 2.5, 10, null, null);
        Grenade("Smoke grenade", "Grenade Smoke One", 1, 0, null, null);

        await _catalog.SaveAsync(TestContext.Current.CancellationToken);
        _questions = await QuestionCatalog.LoadAsync(_catalog);
        _groups = new SuppliesSource().CreateGroups(_questions);
    }

    public ValueTask DisposeAsync() => _catalog.DisposeAsync();

    private IEnumerable<(string Group, string Kind, GeneratedQuizQuestion Question)> Everything(int seeds = 12)
    {
        foreach (var group in _groups)
        {
            foreach (var kind in group.Kinds)
            {
                for (var index = 0; index < kind.PoolSize; index++)
                {
                    for (var seed = 0; seed < seeds; seed++)
                    {
                        if (kind.Ask(index, new Random(seed * 1000 + index)) is { } question)
                        {
                            yield return (group.Name, kind.Name, question);
                        }
                    }
                }
            }
        }
    }

    private IEnumerable<GeneratedQuizQuestion> Of(string group) =>
        Everything().Where(entry => entry.Group == group).Select(entry => entry.Question);

    [Fact]
    public void There_are_six_groups_and_each_has_several_kinds()
    {
        Assert.Equal(
            ["medkits", "bandages and surgical kits", "painkillers", "injectors", "food and drink", "grenades"],
            _groups.Select(group => group.Name));
        Assert.All(_groups, group => Assert.True(group.Kinds.Count >= 3, group.Name));
    }

    [Fact]
    public void Every_question_has_four_different_answers_and_one_right_one()
    {
        var all = Everything().ToArray();
        Assert.NotEmpty(all);
        Assert.All(all, entry =>
        {
            var question = entry.Question;
            Assert.Equal(4, question.Answers.Count);
            Assert.Equal(4, question.Answers.Select(answer => answer.Label).Distinct().Count());
            Assert.InRange(question.CorrectAnswerIndex, 0, 3);
            // The name goes above the picture, never into the question.
            if (question.ItemName is { } name)
            {
                Assert.DoesNotContain(name, question.Question);
            }
        });
    }

    [Fact]
    public void Medkits_never_ask_which_can_stop_a_heavy_bleed_because_only_two_cannot_so_they_ask_which_cannot()
    {
        var questions = Of("medkits").Where(question => question.Question.Contains("NOT stop a heavy bleed")).ToArray();
        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            var heavy = question.Answers
                .Select(answer => _questions.Items.Single(item => item.Name == answer.Label))
                .Select(item => SupplyStats.HasCure(item, SupplyStats.HeavyBleeding))
                .ToArray();
            // Exactly one medkit cannot, and it is the right answer.
            Assert.Single(heavy, has => !has);
            Assert.False(heavy[question.CorrectAnswerIndex]);
        }
    }

    [Fact]
    public void A_painkiller_that_also_treats_contusion_is_the_single_right_answer()
    {
        var questions = Of("painkillers").Where(question => question.Question.Contains("contusion")).ToArray();
        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            var treats = question.Answers
                .Select(answer => SupplyStats.HasCure(_questions.Items.Single(item => item.Name == answer.Label), SupplyStats.Contusion))
                .ToArray();
            Assert.Single(treats, has => has);
            Assert.True(treats[question.CorrectAnswerIndex]);
        }
    }

    [Fact]
    public void Negative_zero_and_positive_changes_are_written_with_their_sign()
    {
        var energy = Of("painkillers")
            .Where(question => question.Question == "How much does this painkiller change your energy?")
            .ToArray();
        Assert.NotEmpty(energy);
        var expected = new Dictionary<string, string>
        {
            ["Pills plain"] = "0", ["Pills antibiotic"] = "+5", ["Pills strong"] = "0", ["Balm soft"] = "-9", ["Balm star"] = "-19"
        };
        Assert.All(energy, question => Assert.Equal(expected[question.ItemName!], question.Answers[question.CorrectAnswerIndex].Label));
        // The wrong answers are values other painkillers have: no made-up step.
        Assert.All(energy, question => Assert.All(question.Answers, answer => Assert.Contains(answer.Label, new[] { "0", "+5", "-9", "-19" })));
        Assert.Contains(energy, question => question.ItemName == "Balm star");
    }

    [Fact]
    public void Zero_is_a_real_value_for_energy_but_not_applicable_for_fragments_and_radius()
    {
        var food = Of("food and drink").ToArray();
        // A drink with no energy and one with a negative hydration are asked about.
        Assert.Contains(food, question => question.Question == "How much energy does this drink give you?"
            && question.ItemName == "Drink A" && question.Answers[question.CorrectAnswerIndex].Label == "0");
        Assert.Contains(food, question => question.Question == "How much does this drink change your hydration?"
            && question.ItemName == "Drink H" && question.Answers[question.CorrectAnswerIndex].Label == "-23");

        // A smoke or stun grenade has no fragments and no explosion radius.
        var grenades = Of("grenades").ToArray();
        var fragments = grenades.Where(question => question.Question.Contains("fragments")).ToArray();
        Assert.NotEmpty(fragments);
        Assert.DoesNotContain(fragments, question => question.ItemName is "Grenade Smoke One" or "Grenade Stun One");
        Assert.DoesNotContain(
            fragments.Where(question => question.IsComparison),
            question => question.Answers.Any(answer => answer.Label is "Grenade Smoke One" or "Grenade Stun One"));
        Assert.All(grenades.Where(question => question.Question.Contains("explosion radius")), question =>
            Assert.DoesNotContain(question.Answers, answer => answer.Label == "0 m" || answer.Label.StartsWith('-')));
    }

    [Fact]
    public void A_name_that_shows_the_fuze_is_never_asked_nor_offered()
    {
        var fuze = Of("grenades").Where(question => question.Question.Contains("fuze")).ToArray();
        Assert.NotEmpty(fuze);
        Assert.DoesNotContain(fuze, question => question.ItemName?.Contains("delay") == true);
        Assert.DoesNotContain(fuze, question => question.Answers.Any(answer => answer.Label.Contains("delay")));
    }

    [Fact]
    public void The_wording_uses_this_medkit_this_bandage_this_injector_and_this_drink()
    {
        var all = Everything().Select(entry => entry.Question.Question).ToHashSet();
        Assert.Contains("How much HP does this medkit have in total?", all);
        Assert.Contains("How many uses does this bandage have?", all);
        Assert.Contains("What does this injector do?", all);
        Assert.Contains("How much does this drink change your hydration?", all);
        Assert.DoesNotContain(all, text => text.Contains("this medical item") && text.Contains("bandage"));
    }

    [Fact]
    public void A_left_out_value_is_not_asked_and_the_left_out_drink_is_in_no_question()
    {
        var provisions = Of("food and drink").ToArray();
        Assert.DoesNotContain(provisions, question => question.ItemName == "Bottle of YMXC water");
        Assert.DoesNotContain(
            provisions.Where(question => !question.Question.Contains("consume")),
            question => question.Answers.Any(answer => answer.Label == "Bottle of YMXC water"));
    }

    [Fact]
    public void Medkits_with_no_value_for_a_bleed_are_not_asked_about_it()
    {
        var questions = Of("medkits").ToArray();
        Assert.DoesNotContain(questions.Where(q => q.Question.Contains("heavy bleed with this medkit")), q => q.ItemName is "Medkit Beta" or "Medkit Gamma");
        Assert.DoesNotContain(questions.Where(q => q.Question.Contains("light bleed with this medkit")), q => q.ItemName == "Medkit Beta");
    }

    [Fact]
    public void A_surgical_kit_is_compared_with_other_items_by_uses_only_and_never_by_use_time()
    {
        var questions = Of("bandages and surgical kits").ToArray();
        Assert.DoesNotContain(
            questions.Where(q => q.Question.Contains("use time") || q.Question.Contains("long does it take")),
            q => q.ItemName?.Contains("Surgical") == true);
        Assert.DoesNotContain(
            questions.Where(q => q.IsComparison && q.Answers.Any(a => a.RevealDetail?.StartsWith("Use time") == true)),
            q => q.Answers.Any(a => a.Label.Contains("Surgical")));
        // A splint says what it fixes in its name: that is not asked.
        Assert.DoesNotContain(questions, q => q.Question.Contains("treat?") && q.ItemName?.Contains("splint") == true);
        // The wrong answers of "what does it treat" share nothing with the right one.
        var treat = questions.Where(q => q.Question.Contains("treat?")).ToArray();
        Assert.NotEmpty(treat);
        Assert.DoesNotContain(treat, q => q.ItemName == "Surgical kit large");
        Assert.All(treat.Where(q => q.ItemName == "Surgical kit small"), q =>
        {
            Assert.Equal("Destroyed limbs", q.Answers[q.CorrectAnswerIndex].Label);
            Assert.DoesNotContain(q.Answers, a => a.Label.Contains("limbs") && a.Label != "Destroyed limbs");
        });
    }

    [Fact]
    public void Which_injector_gives_an_effect_has_three_wrong_injectors_without_anything_of_that_kind()
    {
        var injectors = _questions.Items.Where(item => item.Type == "Injector").Select(StimEffects.Read).OfType<Injector>().ToArray();
        var questions = Of("injectors").Where(question => question.Question.StartsWith("Which injector")).ToArray();
        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            var right = injectors.Single(injector => injector.Item.Name == question.Answers[question.CorrectAnswerIndex].Label);
            var family = right.Benefits.Single(effect => $"Which injector {effect.Phrase}?" == question.Question).Family;
            foreach (var answer in question.Answers.Where((_, index) => index != question.CorrectAnswerIndex))
            {
                var wrong = injectors.Single(injector => injector.Item.Name == answer.Label);
                Assert.DoesNotContain(family, wrong.Families);
                // The chance-based cocktail is never offered.
                Assert.False(wrong.HasRandomEffects);
            }
        }
    }

    [Fact]
    public void What_does_this_injector_do_shows_a_benefit_and_wrong_answers_the_injector_does_not_have()
    {
        var injectors = _questions.Items.Where(item => item.Type == "Injector").Select(StimEffects.Read).OfType<Injector>().ToArray();
        var questions = Of("injectors").Where(question => question.Question == "What does this injector do?").ToArray();
        Assert.NotEmpty(questions);
        Assert.DoesNotContain(questions, question => question.ItemName is "Injector Plain" or "Injector Cocktail");
        foreach (var question in questions)
        {
            var subject = injectors.Single(injector => injector.Item.Name == question.ItemName);
            var correct = question.Answers[question.CorrectAnswerIndex].Label;
            // A benefit of the injector, not a side effect.
            Assert.Contains(correct, subject.Benefits.Select(effect => effect.Text));
            Assert.DoesNotContain(correct, subject.SideEffects.Select(effect => effect.Text));
            var families = question.Answers
                .Where((_, index) => index != question.CorrectAnswerIndex)
                .Select(answer => injectors.SelectMany(i => i.Benefits).First(effect => effect.Text == answer.Label).Family)
                .ToArray();
            Assert.Equal(3, families.Distinct().Count());
            Assert.All(families, family => Assert.DoesNotContain(family, subject.Families));
        }
    }

    [Fact]
    public void Side_effects_are_a_question_of_their_own_and_hidden_effects_are_never_shown()
    {
        var questions = Of("injectors").Where(question => question.Question == "What is a downside of this injector?").ToArray();
        Assert.NotEmpty(questions);
        var shown = Of("injectors").SelectMany(question => question.Answers).Select(answer => answer.Label).ToArray();
        Assert.DoesNotContain(shown, label => label.Contains("Mystery"));
        foreach (var question in questions)
        {
            var subject = _questions.Items.Where(item => item.Type == "Injector").Select(StimEffects.Read).OfType<Injector>()
                .Single(injector => injector.Item.Name == question.ItemName);
            Assert.Contains(question.Answers[question.CorrectAnswerIndex].Label, subject.SideEffects.Select(effect => effect.Text));
        }
    }

    [Fact]
    public void Duplicate_effects_are_merged_and_bleeding_from_cures_and_effects_is_one_effect()
    {
        var strong = StimEffects.Read(_questions.Items.Single(item => item.Name == "Injector Strong"))!;
        // Endurance +20 twice is one benefit; Endurance -10 is a side effect of its own.
        Assert.Single(strong.Benefits, effect => effect.Family == "skill:Endurance");
        Assert.Single(strong.SideEffects, effect => effect.Family == "skill:Endurance");
        Assert.Equal("Endurance +20 for 3 min", strong.Benefits.Single(effect => effect.Family == "skill:Endurance").Text);
        Assert.Equal("Endurance -10 for 1 min", strong.SideEffects.Single(effect => effect.Family == "skill:Endurance").Text);
        // The unknown "Mystery" effect has no text: it counts as a family, but is never shown.
        Assert.Contains("other:Mystery", strong.Families);
        Assert.DoesNotContain(strong.Effects.Where(effect => effect.Text is not null), effect => effect.Family == "other:Mystery");

        var bleed = StimEffects.Read(_questions.Items.Single(item => item.Name == "Injector Bleed"))!;
        Assert.Equal(["Stops light and heavy bleeds for 3 min"], bleed.Benefits.Where(effect => effect.Family == "bleed").Select(effect => effect.Text));
        Assert.Equal("Hydration recovery -1.4/s for 40 s", bleed.SideEffects.Single().Text);
    }

    [Fact]
    public async Task Every_group_gets_an_equal_share_of_the_turns()
    {
        var weights = TestCatalog.PlanWeights.ToDictionary(pair => pair.Key, _ => 0);
        weights["supplies"] = 1;
        var generator = TestCatalog.CreateGenerator(_catalog, weights, [new SuppliesSource()]);
        var counts = new Dictionary<string, int>();
        for (var index = 0; index < 600; index++)
        {
            var question = await generator.GenerateAsync(
                RoundExporter.GameSlug, FirstRound + index, TestContext.Current.CancellationToken);
            Assert.NotNull(question);
            var text = question!.Question;
            var group = text.Contains("medkit") ? "medkits"
                : text.Contains("painkiller") ? "painkillers"
                : text.Contains("injector") ? "injectors"
                : text.Contains("grenade") ? "grenades"
                : text.Contains("food") || text.Contains("drink") ? "food"
                : "bandages";
            counts[group] = counts.GetValueOrDefault(group) + 1;
        }

        Assert.Equal(6, counts.Count);
        Assert.All(counts.Values, count => Assert.InRange(count, 90, 110));
    }
}

/// <summary>Feed values that are lists, zero and negative (T26).</summary>
public sealed class SupplyFeedStatTests : IAsyncLifetime
{
    private readonly TestCatalog _catalog = new();

    public async ValueTask InitializeAsync()
    {
        foreach (var (type, name) in new[]
        {
            ("Drink", "Water"), ("Drink", "Vodka"), ("Food", "Mayo"), ("Smoke grenade", "Smoke"),
            ("Medkit", "Kit"), ("Medkit", "Bare kit"), ("Injector", "Stim"), ("Backpack", "Pack")
        })
        {
            _catalog.Add(type, name).GameItemId = name.ToLowerInvariant().Replace(' ', '-');
        }

        await _catalog.SaveAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => _catalog.DisposeAsync();

    private async Task<Dictionary<(string Item, string Stat), (double? Number, string? Text)>> StoreAsync(string feedJson)
    {
        var feed = TarkovFeedItems.Parse(JsonDocument.Parse(feedJson).RootElement);
        await using var db = _catalog.CreateDbContext();
        var matcher = FeedItemMatcher.Create(
            feed,
            await db.CatalogItems
                .Select(item => new CatalogItemRef(item.PageId, item.GameItemId, item.Name, item.IsActive))
                .ToListAsync(TestContext.Current.CancellationToken));
        await FeedStatSync.ApplyAsync(
            db, feed, matcher, FeedStatTable.Rules, DateTimeOffset.UtcNow, NullLogger.Instance, TestContext.Current.CancellationToken);
        return (await db.ItemStats
                .Where(stat => stat.ContextKey.StartsWith("feed:"))
                .Include(stat => stat.Item)
                .ToListAsync(TestContext.Current.CancellationToken))
            .ToDictionary(stat => (stat.Item.Name, stat.StatCategoryKey), stat => (stat.NumericValue, stat.TextValue));
    }

    private static string Feed(params (string Id, string Properties)[] items) =>
        "{" + string.Join(",", items.Select(item => $"\"{item.Id}\":{{\"types\":[\"x\"],\"properties\":{item.Properties}}}")) + "}";

    [Fact]
    public async Task Zero_and_negative_energy_are_stored_but_zero_fragments_are_not()
    {
        var stored = await StoreAsync(Feed(
            ("water", "{\"energy\":0,\"hydration\":60}"),
            ("vodka", "{\"energy\":0,\"hydration\":-50}"),
            ("mayo", "{\"energy\":100,\"hydration\":-99}"),
            ("smoke", "{\"fragments\":0,\"maxExplosionDistance\":0,\"fuse\":3.5}")));

        Assert.Equal(0, stored[("Water", SupplyStats.FoodEnergy)].Number);
        Assert.Equal(60, stored[("Water", SupplyStats.FoodHydration)].Number);
        Assert.Equal(-50, stored[("Vodka", SupplyStats.FoodHydration)].Number);
        Assert.Equal(-99, stored[("Mayo", SupplyStats.FoodHydration)].Number);
        // Not applicable, so no row.
        Assert.DoesNotContain(stored.Keys, key => key.Item == "Smoke");
    }

    [Fact]
    public async Task A_missing_value_is_not_a_zero_and_a_list_is_stored_as_text_even_when_empty()
    {
        var stored = await StoreAsync(Feed(
            ("kit", "{\"hitpoints\":400,\"cures\":[\"LightBleeding\",\"HeavyBleeding\"],\"hpCostLightBleeding\":45,\"hpCostHeavyBleeding\":null}"),
            ("bare-kit", "{\"hitpoints\":100,\"cures\":[],\"hpCostLightBleeding\":null,\"hpCostHeavyBleeding\":null}"),
            ("stim", "{\"cures\":[\"Pain\"],\"stimEffects\":[{\"type\":\"Skill\",\"skill\":\"Endurance\",\"value\":20,\"duration\":60,\"delay\":1,\"chance\":1}]}")));

        Assert.False(stored.ContainsKey(("Kit", SupplyStats.HpCostHeavyBleed)));
        Assert.False(stored.ContainsKey(("Bare kit", SupplyStats.HpCostLightBleed)));
        Assert.Equal(45, stored[("Kit", SupplyStats.HpCostLightBleed)].Number);
        Assert.Equal("[\"LightBleeding\",\"HeavyBleeding\"]", stored[("Kit", SupplyStats.Cures)].Text);
        // "Cures nothing" is a fact: the medkit cannot stop a heavy bleed.
        Assert.Equal("[]", stored[("Bare kit", SupplyStats.Cures)].Text);
        Assert.Contains("Endurance", stored[("Stim", SupplyStats.StimEffects)].Text);
        Assert.Null(stored[("Stim", SupplyStats.StimEffects)].Number);
    }

    [Fact]
    public async Task A_value_is_only_stored_for_the_types_of_its_rule()
    {
        // A backpack's "energy" is nothing.
        var stored = await StoreAsync(Feed(("pack", "{\"energy\":5,\"cures\":[],\"fragments\":3}")));
        Assert.Empty(stored);
    }
}
