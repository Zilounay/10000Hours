using TenThousandHours.Questions;
using TenThousandHours.Questions.Sources;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>T28: the wrong answers of a caliber question come from the same family, and the name never shows the caliber.</summary>
public sealed class CaliberQuestionTests
{
    // Every caliber text of the real catalog (synced 2026-12-14).
    private static readonly string[] RealCatalogCalibers =
    [
        ".308 Marlin Express", ".338 Lapua Magnum", ".357 Magnum", ".366 TKM", ".45 ACP", ".50 Action Express", ".50 BMG",
        "12.7x108mm", "12.7x55mm", "12/70", "20/70", "23x75mmR", "26x75mm", "30x29mm", "4.6x30mm HK", "40x46mm", "40x53mm",
        "5.45x39mm", "5.56x45mm NATO", "5.7x28mm FN", "5.8x42mm", "6.8x51mm", "7.62x25mm Tokarev", "7.62x39mm",
        "7.62x51mm NATO", "7.62x54mmR", "72.5mm", "9.3x64mm", "9x18mm Makarov", "9x19mm Parabellum", "9x21mm Gyurza",
        "9x39mm", ".300 Blackout"
    ];

    private static async Task<IReadOnlyList<QuestionKind>> KindsAsync(TestCatalog catalog)
    {
        await catalog.SaveAsync(TestContext.Current.CancellationToken);
        var questionCatalog = await QuestionCatalog.LoadAsync(catalog);
        return new CaliberSource().CreateGroups(questionCatalog).Single().Kinds;
    }

    /// <summary>Every question of a kind, asked with many random seeds.</summary>
    private static List<GeneratedQuizQuestion> AskAll(QuestionKind kind, int seeds = 40)
    {
        var questions = new List<GeneratedQuizQuestion>();
        for (var index = 0; index < kind.PoolSize; index++)
        {
            for (var seed = 0; seed < seeds; seed++)
            {
                questions.Add(kind.Ask(index, new Random(seed * 7919 + index))!);
            }
        }

        return questions;
    }

    private static string Correct(GeneratedQuizQuestion question) => question.Answers[question.CorrectAnswerIndex].Label;

    private static IEnumerable<string> Wrong(GeneratedQuizQuestion question) =>
        question.Answers.Where((_, index) => index != question.CorrectAnswerIndex).Select(answer => answer.Label);

    private static CaliberFamily FamilyOf(string caliberName) =>
        CaliberFamilies.All.Single(family => family.Calibers.Any(caliber => caliber.Name == caliberName));

    [Fact]
    public void The_table_is_the_decided_one()
    {
        Assert.Equal(
            [
                "4.6x30mm HK|5.7x28mm FN|7.62x25mm Tokarev|9x18mm Makarov|9x19mm Parabellum|9x21mm Gyurza|.357 Magnum|.45 ACP|.50 Action Express",
                "5.45x39mm|5.56x45mm NATO|5.8x42mm|.300 Blackout|7.62x39mm|9x39mm|.366 TKM",
                "6.8x51mm|7.62x51mm NATO|.308 Marlin Express|7.62x54mmR|.338 Lapua Magnum|9.3x64mm|12.7x55mm|.50 BMG|12.7x108mm",
                "20/70|16/70|12/70|23x75mmR",
                "26x75mm|30x29mm|40x46mm|40x53mm|72.5mm"
            ],
            CaliberFamilies.All.Select(family => string.Join('|', family.Calibers.Select(caliber => caliber.Name))));
    }

    [Fact]
    public void Every_caliber_of_the_real_catalog_is_in_the_table_except_the_toy_guns()
    {
        foreach (var text in RealCatalogCalibers)
        {
            Assert.NotNull(Assert.Single(CaliberFamilies.Parse(text)).Caliber);
        }

        Assert.Null(Assert.Single(CaliberFamilies.Parse("20x1mm")).Caliber);
    }

    [Theory]
    [InlineData("9x19mm", "9x19mm Parabellum")]
    [InlineData("9x19", "9x19mm Parabellum")]
    [InlineData("9X19MM PARABELLUM", "9x19mm Parabellum")]
    [InlineData("9×19mm Parabellum", "9x19mm Parabellum")]
    [InlineData("7.62x54R", "7.62x54mmR")]
    [InlineData("7.62x54 mmR", "7.62x54mmR")]
    [InlineData("7.62 x 51mm NATO", "7.62x51mm NATO")]
    [InlineData(".300 BLK", ".300 Blackout")]
    [InlineData(".338 LM", ".338 Lapua Magnum")]
    [InlineData(".308 ME", ".308 Marlin Express")]
    [InlineData(".50 AE", ".50 Action Express")]
    [InlineData("12ga", "12/70")]
    [InlineData("12 Gauge", "12/70")]
    [InlineData("16ga", "16/70")]
    [InlineData("20ga", "20/70")]
    [InlineData("9x18PM", "9x18mm Makarov")]
    [InlineData("9x18PMM", "9x18mm Makarov")]
    [InlineData("5.56x45", "5.56x45mm NATO")]
    [InlineData("12.7x99mm NATO", ".50 BMG")]
    public void Spelling_does_not_matter(string text, string expected) =>
        Assert.Equal(expected, Assert.Single(CaliberFamilies.Parse(text)).Caliber?.Name);

    [Fact]
    public void A_text_that_two_calibers_share_is_not_guessed()
    {
        Assert.Null(Assert.Single(CaliberFamilies.Parse("40mm")).Caliber);
        Assert.Null(Assert.Single(CaliberFamilies.Parse("7.62")).Caliber);
    }

    [Fact]
    public async Task Wrong_answers_never_leave_the_family_of_the_right_answer()
    {
        await using var catalog = new TestCatalog();
        var weapons = new[]
        {
            ("Pistol", "9x19mm Parabellum"), ("Pistol", ".50 Action Express"), ("Pistol", "4.6x30mm HK"),
            ("Assault rifle", "5.45x39mm"), ("Assault rifle", ".366 TKM"), ("Assault rifle", "5.56x45mm NATO"),
            ("Bolt-action rifle", "12.7x108mm"), ("Bolt-action rifle", "6.8x51mm"), ("Bolt-action rifle", ".338 Lapua Magnum"),
            ("Shotgun", "12/70"), ("Shotgun", "20/70"), ("Shotgun", "23x75mmR"),
            ("Grenade launcher", "40x46mm"), ("Rocket launcher", "72.5mm"), ("Signal pistol", "26x75mm"),
            // The family follows the caliber, not the weapon type.
            ("Pistol", "7.62x54mmR"), ("Shotgun", "7.62x54mmR"), ("Revolver", "12.7x55mm"), ("Assault rifle", ".300 Blackout")
        };
        for (var i = 0; i < weapons.Length; i++)
        {
            catalog.Add(weapons[i].Item1, $"Test gun {i}", ("caliber", weapons[i].Item2));
        }

        var kind = (await KindsAsync(catalog)).Single(kind => kind.Name == "weapons");
        var questions = AskAll(kind);
        Assert.Equal(weapons.Length * 40, questions.Count);
        foreach (var question in questions)
        {
            var family = FamilyOf(Correct(question));
            Assert.Equal(4, question.Answers.Count);
            Assert.Equal(4, question.Answers.Select(answer => answer.Label).Distinct().Count());
            Assert.All(question.Answers, answer => Assert.Contains(family.Calibers, caliber => caliber.Name == answer.Label));
        }

        // The pistol in a rifle caliber gets rifle rounds.
        Assert.Contains(questions, question => Correct(question) == "7.62x54mmR");
        Assert.DoesNotContain(
            questions.Where(question => Correct(question) == "7.62x54mmR"),
            question => Wrong(question).Any(label => FamilyOf(label).Name != "Large rifle"));
    }

    [Fact]
    public async Task Wrong_answers_are_the_five_nearest_in_the_list()
    {
        await using var catalog = new TestCatalog();
        catalog.Add("Pistol", "Test pistol", ("caliber", "9x19mm Parabellum"));
        catalog.Add("Pistol", "Test SMG", ("caliber", ".50 Action Express"));
        var kind = (await KindsAsync(catalog)).Single(kind => kind.Name == "weapons");
        var questions = AskAll(kind, seeds: 300);

        // 9x19mm sits at place 5 of 9: the five nearest are 9x18, 9x21, 7.62x25, .357 and (tied with 5.7x28) .45 ACP.
        var nineMillimetre = questions.Where(question => Correct(question) == "9x19mm Parabellum").SelectMany(Wrong).ToHashSet();
        Assert.Equal(
            new HashSet<string> { "9x18mm Makarov", "9x21mm Gyurza", "7.62x25mm Tokarev", ".357 Magnum", ".45 ACP" },
            nineMillimetre);

        // The largest: .45 ACP, .357, 9x21, 9x19 and 9x18 are the nearest five. Never 4.6x30.
        var fifty = questions.Where(question => Correct(question) == ".50 Action Express").SelectMany(Wrong).ToHashSet();
        Assert.Equal(
            new HashSet<string> { ".45 ACP", ".357 Magnum", "9x21mm Gyurza", "9x19mm Parabellum", "9x18mm Makarov" },
            fifty);
    }

    [Theory]
    [InlineData("5.56x45mm NATO, .300 Blackout", "5.56x45mm NATO", ".300 Blackout")]
    [InlineData("7.62x39mm, .366 TKM", "7.62x39mm", ".366 TKM")]
    [InlineData("7.62x51mm NATO, 6.8x51mm", "7.62x51mm NATO", "6.8x51mm")]
    [InlineData("5.56x45mm NATO,.300 BLK", "5.56x45mm NATO", ".300 Blackout")]
    [InlineData("5.56x45 NATO ,  .300 AAC Blackout", "5.56x45mm NATO", ".300 Blackout")]
    [InlineData("7.62x39 , .366TKM", "7.62x39mm", ".366 TKM")]
    [InlineData("7.62x51mm NATO, 6.8x51", "7.62x51mm NATO", "6.8x51mm")]
    public async Task A_magazine_with_two_calibers_has_one_right_answer_and_never_offers_the_other(
        string text, string answer, string other)
    {
        await using var catalog = new TestCatalog();
        catalog.Add("Magazine", "Test magazine 30-round magazine", ("caliber", text));
        var kind = (await KindsAsync(catalog)).Single(kind => kind.Name == "magazines");
        var questions = AskAll(kind, seeds: 200);
        Assert.All(questions, question =>
        {
            Assert.Equal(answer, Correct(question));
            Assert.DoesNotContain(other, question.Answers.Select(option => option.Label));
            Assert.Single(question.Answers, option => option.Label == answer);
        });
    }

    [Fact]
    public async Task An_item_that_leaves_too_few_wrong_answers_is_not_asked()
    {
        await using var catalog = new TestCatalog();
        catalog.Add("Magazine", "Two gauges 8-shell magazine", ("caliber", "12/70, 20/70"));
        catalog.Add("Magazine", "Plain gauge 8-shell magazine", ("caliber", "12/70"));
        var kind = (await KindsAsync(catalog)).Single(kind => kind.Name == "magazines");
        Assert.Equal(1, kind.PoolSize);
    }

    [Fact]
    public async Task A_caliber_that_is_not_in_the_table_is_never_asked_or_offered()
    {
        await using var catalog = new TestCatalog();
        catalog.Add("Pistol", "Toy gun 20x1mm toy gun", ("caliber", "20x1mm"));
        catalog.Add("Pistol", "Future gun", ("caliber", "9x19mm Parabellum, 20x1mm"));
        catalog.Add("Pistol", "New gun", ("caliber", "6x6mm New"));
        catalog.Add("Pistol", "Real gun", ("caliber", "9x19mm Parabellum"));
        var kind = (await KindsAsync(catalog)).Single(kind => kind.Name == "weapons");
        Assert.Equal(2, kind.PoolSize);
        foreach (var question in AskAll(kind))
        {
            Assert.Equal("9x19mm Parabellum", Correct(question));
            Assert.All(question.Answers, answer => Assert.DoesNotContain("20x1", answer.Label));
            Assert.All(question.Answers, answer => Assert.DoesNotContain("6x6", answer.Label));
        }
    }

    [Fact]
    public async Task The_name_never_shows_the_caliber_or_an_alias()
    {
        await using var catalog = new TestCatalog();
        var items = new List<(Caliber Caliber, string Alias)>();
        foreach (var caliber in CaliberFamilies.All.SelectMany(family => family.Calibers))
        {
            foreach (var alias in caliber.Aliases.Prepend(caliber.Name).Where(alias => !alias.All(char.IsDigit)))
            {
                items.Add((caliber, alias));
            }
        }

        for (var i = 0; i < items.Count; i++)
        {
            var (caliber, alias) = items[i];
            catalog.Add("Magazine", $"Test {alias} 30-round magazine {i}", ("caliber", caliber.Name));
            catalog.Add("Assault rifle", $"Test rifle {i} ({alias}) assault rifle", ("caliber", caliber.Name));
        }

        var kinds = await KindsAsync(catalog);
        foreach (var kind in kinds)
        {
            Assert.True(kind.PoolSize > items.Count / 2);
            foreach (var question in AskAll(kind, seeds: 1))
            {
                var caliber = CaliberFamilies.All.SelectMany(family => family.Calibers).Single(c => c.Name == Correct(question));
                var check = CaliberFamilies.CheckName(question.ItemName!, caliber);
                Assert.False(check.HadAlias, question.ItemName);
                Assert.False(check.InsideWord, question.ItemName);
                Assert.DoesNotContain("()", question.ItemName);
            }
        }
    }

    [Theory]
    [InlineData("SVD 7.62x54R 10-round magazine", "7.62x54mmR", "SVD 10-round magazine")]
    [InlineData("MP-153 12ga 6-shell magazine", "12/70", "MP-153 6-shell magazine")]
    [InlineData("Stechkin APS 9x18PM machine pistol", "9x18mm Makarov", "Stechkin APS machine pistol")]
    [InlineData("Glock .45 ACP 13-round magazine", ".45 ACP", "Glock 13-round magazine")]
    [InlineData("AI AXMC .338 LM 10-round magazine", ".338 Lapua Magnum", "AI AXMC 10-round magazine")]
    [InlineData("M203 40mm underbarrel grenade launcher", "40x46mm", "M203 underbarrel grenade launcher")]
    [InlineData("GP-25 Kostyor 40mm underbarrel grenade launcher", "40x53mm", "GP-25 Kostyor underbarrel grenade launcher")]
    [InlineData("Desert Eagle .50 AE 7-round magazine", ".50 Action Express", "Desert Eagle 7-round magazine")]
    public async Task The_name_loses_the_caliber(string name, string caliber, string expected)
    {
        await using var catalog = new TestCatalog();
        catalog.Add("Magazine", name, ("caliber", caliber));
        var kind = (await KindsAsync(catalog)).Single(kind => kind.Name == "magazines");
        Assert.Equal(expected, kind.Ask(0, new Random(1))!.ItemName);
    }

    [Theory]
    [InlineData("Kalashnikov AK-308 7.62x51 assault rifle", "7.62x51mm NATO")]
    [InlineData("Saiga-308/AK-308 7.62x51 ProMag 24-round magazine", "7.62x51mm NATO")]
    [InlineData("SAG AK-545 5.45x39 carbine", "5.45x39mm")]
    [InlineData("AK-74 \"Saiga 545\" 5.45x39 10-round magazine", "5.45x39mm")]
    public async Task An_item_whose_name_holds_the_caliber_inside_a_longer_word_is_skipped(string name, string caliber)
    {
        await using var catalog = new TestCatalog();
        catalog.Add("Assault rifle", name, ("caliber", caliber));
        catalog.Add("Assault rifle", "Plain rifle", ("caliber", caliber));
        var kind = (await KindsAsync(catalog)).Single(kind => kind.Name == "weapons");
        Assert.Equal(1, kind.PoolSize);
        Assert.Equal("Plain rifle", kind.Ask(0, new Random(1))!.ItemName);
    }

    [Theory]
    [InlineData("PMAG 7.62", "7.62x51mm NATO", true)]
    [InlineData("UMP 45", ".45 ACP", true)]
    [InlineData("USP .45", ".45 ACP", true)]
    [InlineData("AXMC 338LM", ".338 Lapua Magnum", true)]
    [InlineData("AK-308", "7.62x51mm NATO", true)]
    [InlineData("Vector .45ACP", ".45 ACP", true)]
    [InlineData("PMAG 30", "5.56x45mm NATO", false)]
    [InlineData("M4A1", "5.56x45mm NATO", false)]
    [InlineData("MP5", "9x19mm Parabellum", false)]
    [InlineData("AK-74M", "5.45x39mm", false)]
    public async Task An_item_whose_short_name_on_the_picture_shows_the_caliber_is_skipped(
        string shortName, string caliber, bool skipped)
    {
        await using var catalog = new TestCatalog();
        var item = catalog.Add("Magazine", "Test thing 30-round magazine", ("caliber", caliber));
        item.FeedShortName = shortName;
        var kind = (await KindsAsync(catalog)).Single(kind => kind.Name == "magazines");
        Assert.Equal(skipped ? 0 : 1, kind.PoolSize);
    }

    [Fact]
    public async Task An_item_without_a_picture_short_name_is_kept()
    {
        await using var catalog = new TestCatalog();
        catalog.Add("Magazine", "Test thing 30-round magazine", ("caliber", "9x19mm Parabellum"));
        Assert.Equal(1, (await KindsAsync(catalog)).Single(kind => kind.Name == "magazines").PoolSize);
    }
}
