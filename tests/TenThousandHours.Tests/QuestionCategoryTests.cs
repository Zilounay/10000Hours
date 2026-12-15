using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using TenThousandHours.Questions;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>What each category asks (T21), over 24 hours of a small catalog with every item type that matters.</summary>
public sealed class QuestionCategoryTests : IAsyncLifetime
{
    private const long FirstRound = 496_000L * RoundExporter.RoundsPerHour;
    private const int Rounds = 24 * RoundExporter.RoundsPerHour;

    private static readonly Dictionary<string, string> PartTypes = new()
    {
        ["Foregrip"] = "foregrip",
        ["Pistol grip"] = "pistol grip",
        ["Stock"] = "stock",
        ["Chassis"] = "chassis",
        ["Flash hider/muzzle brake"] = "muzzle device",
        ["Suppressor"] = "suppressor",
        ["Muzzle adapter"] = "muzzle adapter"
    };

    private static readonly string[] WeaponTypes =
        ["Assault rifle", "Submachine gun", "Pistol", "Bolt-action rifle", "Shotgun"];

    private readonly TestCatalog _catalog = new();
    private IReadOnlyList<GeneratedQuizQuestion> _questions = [];

    // Item names start with their type, so a test can see what was compared.
    private static string TypeOf(string itemName) => itemName[..itemName.IndexOf('#')];

    public async ValueTask InitializeAsync()
    {
        FillCatalog(_catalog);
        _catalog.AddGameData();
        new QuestWorld().AddTo(_catalog);
        await _catalog.SaveAsync(TestContext.Current.CancellationToken);
        var generator = TestCatalog.CreateGenerator(_catalog);
        var questions = new List<GeneratedQuizQuestion>();
        for (var round = FirstRound; round < FirstRound + Rounds; round++)
        {
            var question = await generator.GenerateAsync(
                RoundExporter.GameSlug, round, TestContext.Current.CancellationToken);
            Assert.NotNull(question);
            questions.Add(question);
        }

        _questions = questions;
    }

    public ValueTask DisposeAsync() => _catalog.DisposeAsync();

    private static void FillCatalog(TestCatalog catalog)
    {
        // "AA", "AB"...: a name without digits, which would be taken for a value.
        static string Name(string type, int index) => $"{type}#{(char)('A' + index / 26)}{(char)('A' + index % 26)}";

        for (var i = 0; i < 30; i++)
        {
            foreach (var type in PartTypes.Keys)
            {
                catalog.Add(
                    type, Name(type, i),
                    ("ergonomics", i % 12 - 3), ("recoil", i == 0 ? 0 : -(i % 10) - 1), ("accuracy", i), ("heat", i),
                    ("modes", i), ("weight", 0.1 * i + 0.1), ("loot_xp", 5 * (i % 6)));
            }

            foreach (var type in new[] { "Handguard", "Barrel", "Scope" })
            {
                catalog.Add(type, Name(type, i), ("ergonomics", i - 12), ("recoil", -i), ("weight", 0.2 * i + 0.1));
            }

            foreach (var type in new[] { "Round", "Slug", "Buckshot" })
            {
                catalog.Add(
                    type, Name(type, i),
                    ("damage", 30 + i * 3), ("penetration", 5 + i * 2), ("recoil", i - 15), ("accuracy", i),
                    ("checkaccuracy", i), ("mods", i), ("penalties", i), ("durability_burn", i),
                    ("bullet_velocity", 300 + i * 17), ("armor_damage", 20 + i), ("h_bleed_chance", 3 + i),
                    ("l_bleed_chance", 4 + i), ("fragmentation", 5 + i));
            }

            foreach (var type in WeaponTypes)
            {
                catalog.Add(
                    type, Name(type, i),
                    ("ergonomics", 30 + i), ("rof", type == "Assault rifle" ? 600 + i % 8 * 50 : 30),
                    ("range", 100 + i % 7 * 50), ("recoil", 50 + i), ("moa", i), ("exam_xp", i),
                    ("caliber", new[] { "5.56x45mm NATO", "9x19mm", "12/70", "7.62x39mm", ".45 ACP" }[i % 5]));
            }

            catalog.Add(
                "Helmet", Name("Helmet", i),
                ("armor", i % 5 + 1), ("durability", 20 + i), ("ricochetchance", i < 20 ? "High" : i < 25 ? "Medium" : "Low"));
            catalog.Add(
                "Armor vest", Name("Armor vest", i),
                ("armor", 2), ("default_plates_armor_class", i % 4 + 3), ("durability", 100 + i * 7));
            catalog.Add("Chest rig", Name("Chest rig", i), ("slots", 6 + i % 9));
            catalog.Add("Food", Name("Food", i), ("use_time", 2 + i % 6));
            foreach (var trader in new[] { "Mechanic", "Prapor", "Ref" })
            {
                var item = catalog.Add("Electronics", Name("Electronics", i) + trader, ("sockets", i));
                catalog.AddOffer(item, trader, playerBuys: true, 10_000 + i * 1_500);
                catalog.AddOffer(item, trader, playerBuys: false, 4_000 + i * 700);
            }
        }
    }

    private IEnumerable<GeneratedQuizQuestion> Of(string category) =>
        _questions.Where(question => question.Category == category);

    [Fact]
    public void The_mix_follows_the_weights()
    {
        var cycles = _questions.Count / 48.0;
        foreach (var (category, weight) in TestCatalog.PlanWeights)
        {
            var expected = weight * cycles;
            Assert.InRange(Of(category).Count(), expected - weight, expected + weight);
        }
    }

    [Fact]
    public async Task One_round_on_its_own_gives_the_same_question_as_the_whole_export()
    {
        foreach (var index in new[] { 4_319, 0, 179, 180, 2_500, 2_499, 361 })
        {
            var question = await TestCatalog.CreateGenerator(_catalog).GenerateAsync(
                RoundExporter.GameSlug, FirstRound + index, TestContext.Current.CancellationToken);
            Assert.Equal(JsonSerializer.Serialize(_questions[index]), JsonSerializer.Serialize(question));
        }
    }

    [Fact]
    public void No_question_comes_twice_in_one_hour()
    {
        foreach (var hour in _questions.Chunk(RoundExporter.RoundsPerHour))
        {
            Assert.Equal(hour.Length, hour.Select(question => question.Identity).Distinct().Count());
        }
    }

    [Fact]
    public void An_identity_is_the_text_with_the_item_or_with_the_set_of_answers()
    {
        GeneratedQuizQuestion Ask(string[] answers, string? itemName, bool isComparison) =>
            new("Q", answers.Select(answer => new QuizAnswerOption(answer)).ToArray(), 0, null, itemName, isComparison);

        Assert.Equal(Ask(["1", "2"], "A", false).Identity, Ask(["3", "4"], "A", false).Identity);
        Assert.NotEqual(Ask(["1", "2"], "A", false).Identity, Ask(["1", "2"], "B", false).Identity);
        Assert.Equal(Ask(["1", "2"], null, true).Identity, Ask(["2", "1"], null, true).Identity);
        Assert.NotEqual(Ask(["1", "2"], null, true).Identity, Ask(["1", "3"], null, true).Identity);
    }

    [Fact]
    public void Every_part_type_is_asked_for_ergonomics_and_recoil()
    {
        var texts = Of("parts").Select(question => question.Question).ToHashSet();
        foreach (var noun in PartTypes.Values)
        {
            Assert.Contains($"What is the ergonomics of this {noun}?", texts);
            Assert.Contains($"By how much does this {noun} reduce recoil?", texts);
            Assert.Contains($"Which {noun} reduces recoil the most?", texts);
            Assert.Contains($"Which {noun} has the highest ergonomics?", texts);
        }

        Assert.DoesNotContain(texts, text => Regex.IsMatch(text, "handguard|barrel|scope"));
    }

    [Fact]
    public void Parts_alternate_the_four_groups_and_the_two_stats()
    {
        static string GroupOf(GeneratedQuizQuestion question) =>
            TypeOf(question.ItemName ?? question.Answers[0].Label) switch
            {
                "Stock" or "Chassis" => "stocks",
                "Flash hider/muzzle brake" or "Suppressor" or "Muzzle adapter" => "muzzle devices",
                var type => type
            };

        var parts = Of("parts").ToArray();
        var perGroup = parts.GroupBy(GroupOf).Select(group => group.Count()).ToArray();
        Assert.Equal(4, perGroup.Length);
        Assert.InRange(perGroup.Max() - perGroup.Min(), 0, 1);
        var recoil = parts.Count(question => question.Question.Contains("recoil"));
        Assert.InRange(recoil * 2 - parts.Length, -2, 2);

        var ammo = Of("ammo").ToArray();
        var damage = ammo.Count(question => question.Question.Contains("damage"));
        Assert.InRange(damage * 2 - ammo.Length, -2, 2);
    }

    [Fact]
    public void Only_items_of_one_type_are_compared()
    {
        // craft-time compares the crafts of one station (plan 3.3), whose products are of mixed types.
        Assert.All(
            _questions.Where(question => question.IsComparison && question.Category != "crafts"),
            question => Assert.Single(question.Answers.Select(answer => TypeOf(answer.Label)).Distinct()));
    }

    [Fact]
    public void Ammunition_is_never_asked_for_its_recoil()
    {
        foreach (var question in _questions.Where(question => question.Question.Contains("recoil")))
        {
            Assert.Equal("parts", question.Category);
            Assert.Contains(TypeOf(question.ItemName ?? question.Answers[0].Label), PartTypes.Keys);
        }
    }

    [Fact]
    public void Stats_that_are_not_on_the_list_are_never_asked()
    {
        Assert.DoesNotContain(
            _questions.SelectMany(question => question.Answers.Select(answer => answer.RevealDetail).Append(question.Question)),
            text => text is not null
                && Regex.IsMatch(text, "accuracy|mods|modes|penalties|moa|exam|burn|heat", RegexOptions.IgnoreCase));
    }

    [Fact]
    public void A_part_that_does_not_change_the_recoil_is_not_asked_for_it()
    {
        var recoil = Of("parts").Where(question => question.Question.Contains("recoil")).ToArray();
        Assert.DoesNotContain(recoil, question => question.ItemName?.EndsWith("#AA") == true);
        Assert.DoesNotContain(
            recoil.SelectMany(question => question.Answers),
            answer => answer.Label is "0%" or "-0%" || answer.RevealDetail is "Recoil: 0%" or "Recoil: -0%");
    }

    [Fact]
    public void The_right_answer_to_a_recoil_question_is_the_largest_reduction()
    {
        static double Reduction(QuizAnswerOption answer) =>
            -double.Parse(Regex.Match(answer.RevealDetail!, @"^Recoil: (-[\d.]+)%$").Groups[1].Value);

        var most = Of("parts").Where(question => question.Question.EndsWith("reduces recoil the most?")).ToArray();
        Assert.NotEmpty(most);
        Assert.All(most, question => Assert.Equal(
            question.Answers.Max(Reduction), Reduction(question.Answers[question.CorrectAnswerIndex])));
    }

    [Fact]
    public void Semi_automatic_guns_are_not_asked_for_their_rate_of_fire()
    {
        var rateOfFire = Of("weapons").Where(question => question.Question.Contains("rate of fire")).ToArray();
        Assert.NotEmpty(rateOfFire);
        Assert.All(rateOfFire, question => Assert.Contains("assault rifle", question.Question));
    }

    [Fact]
    public void A_ricochet_question_has_one_helmet_with_the_asked_chance()
    {
        var ricochet = Of("armor").Where(question => question.Question.Contains("ricochet")).ToArray();
        Assert.Equal(3, ricochet.Select(question => question.Question).Distinct().Count());
        Assert.All(ricochet, question =>
        {
            var chance = Regex.Match(question.Question, "^Which helmet has a (high|medium|low) ricochet chance\\?$").Groups[1].Value;
            var matching = question.Answers.Where(answer => answer.RevealDetail == $"Ricochet chance: {chance}");
            Assert.Same(question.Answers[question.CorrectAnswerIndex], Assert.Single(matching));
        });
    }

    [Fact]
    public void Armor_class_answers_stay_within_one_to_six()
    {
        var values = Of("armor").Where(question => question.Question.StartsWith("What") && question.Question.Contains("class")).ToArray();
        Assert.NotEmpty(values);
        Assert.All(values.SelectMany(question => question.Answers), answer => Assert.InRange(int.Parse(answer.Label), 1, 6));
    }

    [Fact]
    public void Every_question_has_four_different_answers()
    {
        Assert.All(_questions, question =>
        {
            Assert.Equal(4, question.Answers.Select(answer => answer.Label).Distinct().Count());
            Assert.InRange(question.CorrectAnswerIndex, 0, 3);
        });
    }

    [Fact]
    public void What_Ref_pays_is_never_asked()
    {
        Assert.Contains(Of("trader-sells"), question => question.Question.Contains("Ref"));
        Assert.DoesNotContain(Of("trader-buys"), question => question.Question.Contains("Ref"));
    }

    [Fact]
    public async Task Stats_counts_the_categories_of_an_export()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"tth-stats-{Guid.NewGuid():N}");
        try
        {
            var hour = new DateTime(2026, 12, 15, 6, 0, 0, DateTimeKind.Utc);
            var generator = TestCatalog.CreateGenerator(_catalog);
            await new RoundExporter(generator, _catalog, NullLogger<RoundExporter>.Instance).ExportAsync(
                directory, directory, hour, hour, hour.AddHours(2), null, TestContext.Current.CancellationToken);

            var stats = await RoundStats.ReadAsync(directory, TestContext.Current.CancellationToken);
            Assert.Equal(2, stats.Hours);
            Assert.Equal(360, stats.Rounds);
            Assert.Equal(0, stats.EmptyRounds);
            Assert.Equal(0, stats.RepeatsWithinAnHour);
            var firstRound = new DateTimeOffset(hour).ToUnixTimeSeconds() / RoundExporter.RoundSeconds;
            var expected = Enumerable.Range(0, 360)
                .GroupBy(index => generator.Schedule.At(firstRound + index).Category)
                .ToDictionary(group => group.Key, group => group.Count());
            Assert.Equal(expected.OrderBy(count => count.Key), stats.Categories.OrderBy(count => count.Key));
            Assert.Contains(stats.Format(generator.Schedule), line => line.StartsWith("ammo ") && line.Contains("10.4%"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
