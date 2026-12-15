using System.Text.Json;
using TenThousandHours.Data;
using TenThousandHours.Questions;
using TenThousandHours.Questions.Sources;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>"Name this item" (T53, plan 3.5).</summary>
public sealed class ItemNameQuestionTests
{
    private static long _nextPageId = 1000;

    private static QuizItem Item(
        string type,
        string name,
        string? shortName = null,
        PopularityTier tier = PopularityTier.Known,
        long? pageId = null) =>
        new(pageId ?? Interlocked.Increment(ref _nextPageId), name, null, type, true,
            new Dictionary<string, double>(), new Dictionary<string, string>(), shortName, tier);

    /// <summary>A catalog where every item has a clean picture.</summary>
    private static QuestionCatalog Catalog(params QuizItem[] items) =>
        new(items, []) { CleanImages = items.ToDictionary(item => item.PageId, item => $"{item.PageId}-clean.webp") };

    private static ItemNameCandidateSet Build(QuestionCatalog catalog, ItemNameList? list = null) =>
        ItemNameCandidates.Build(catalog, list ?? ItemNameList.Empty, item => catalog.CleanImages.ContainsKey(item.PageId));

    private static ItemNameList List(string json) => ItemNameList.Parse(json);

    // ---- The real catalog (a snapshot in Fixtures) and the real item-names.json ----

    private static readonly Lazy<QuestionCatalog> RealCatalog = new(() =>
    {
        using var document = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "item-names-catalog.json")));
        var items = new List<QuizItem>();
        var clean = new Dictionary<long, string>();
        foreach (var row in document.RootElement.GetProperty("items").EnumerateArray())
        {
            var type = row[4].GetString()!;
            if (PageSkipRules.IsNeverUsedType(type))
            {
                continue;
            }

            var item = new QuizItem(
                row[0].GetInt64(), row[1].GetString()!, row[2].GetString(), ItemTypes.Normalize(type), true,
                new Dictionary<string, double>(), new Dictionary<string, string>(), row[3].GetString(),
                row[5].GetString() switch { "K" => PopularityTier.Known, "O" => PopularityTier.Obscure, _ => PopularityTier.Familiar });
            items.Add(item);
            if (row[6].GetInt32() == 1)
            {
                clean[item.PageId] = $"{item.PageId}-clean.webp";
            }
        }

        return new QuestionCatalog(items, []) { CleanImages = clean };
    });

    private static ItemNameList RealList() =>
        ItemNameList.Load(Path.Combine(AppContext.BaseDirectory, ItemNameList.FileName));

    [Fact]
    public void The_real_file_is_copied_next_to_the_program_and_parses()
    {
        var list = RealList();
        Assert.True(list.Entries.Count >= 43);
        Assert.Contains(list.Entries, entry => entry.Item == "AKS-74U");
    }

    [Fact]
    public void On_the_real_catalog_every_entry_resolves_and_the_pool_has_at_least_150_subjects()
    {
        var candidates = Build(RealCatalog.Value, RealList());
        Assert.Empty(candidates.Warnings);
        Assert.True(candidates.Subjects.Count >= 150, $"Only {candidates.Subjects.Count} subjects.");
        Assert.Contains(candidates.Subjects, subject => subject.IsCurated && subject.Mode == ItemNameMode.LookAlike);
        Assert.Contains(candidates.Subjects, subject => subject.IsCurated && subject.Mode == ItemNameMode.Misspelling);
        Assert.Contains(candidates.Subjects, subject => !subject.IsCurated);
    }

    [Theory]
    [InlineData("Alyonka chocolate bar")]
    [InlineData("Bottle of Dan Jackiel whiskey")]
    [InlineData("Bottle of OLOLO Multivitamins")]
    [InlineData("Can of Majaica coffee beans")]
    [InlineData("Clin window cleaner")]
    [InlineData("Crickent lighter")]
    [InlineData("FireKlean gun lube")]
    [InlineData("LVNDMARK's rat poison")]
    [InlineData("Malboro Cigarettes")]
    [InlineData("Ortodontox toothpaste")]
    [InlineData("PAID AntiRoach spray")]
    [InlineData("Press pass (issued for NoiceGuy)")]
    [InlineData("Schaman shampoo")]
    [InlineData("Shustrilo sealing foam")]
    [InlineData("Slickers chocolate bar")]
    [InlineData("Tube of Poxeram cold welding")]
    [InlineData("Ultralink satellite communication module")]
    [InlineData("Wilston cigarettes")]
    [InlineData("Apollo Soyuz cigarettes")]
    [InlineData("BakeEzy cook book")]
    [InlineData("42 Signature Blend English Tea")]
    [InlineData("Pack of Tarker dried meat")]
    [InlineData("TerraGroup \"Blue Folders\" materials")]
    [InlineData("Burris FastFire 3 reflex sight")]
    [InlineData("Leupold DeltaPoint Reflex Sight")]
    [InlineData("Steiner LAS/TAC 2 tactical flashlight")]
    [InlineData("Daniel Defense WAVE QD sound suppressor")]
    public void On_the_real_catalog_an_item_whose_picture_prints_its_name_is_never_asked(string name)
    {
        var catalog = RealCatalog.Value;
        Assert.Contains(catalog.Items, item => item.Name == name);
        var key = ItemNameCandidates.Normalize(name);
        Assert.DoesNotContain(
            Build(catalog, RealList()).Subjects,
            subject => ItemNameCandidates.Normalize(subject.Item.Name) == key || ItemNameCandidates.Normalize(subject.Label) == key);
    }

    [Fact]
    public void On_the_real_catalog_a_wrong_spelling_is_never_a_real_name_and_a_look_alike_always_is()
    {
        var catalog = RealCatalog.Value;
        var real = catalog.Items
            .SelectMany(item => new[] { item.Name, item.ShortName, item.FeedShortName, item.VariantKey })
            .Where(name => name is not null)
            .Select(name => ItemNameCandidates.Normalize(name!))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var subject in Build(catalog, RealList()).Subjects)
        {
            Assert.Equal(3, subject.WrongLabels.Count);
            var labels = subject.WrongLabels.Prepend(subject.Label).Select(ItemNameCandidates.Normalize).ToArray();
            Assert.Equal(4, labels.Distinct(StringComparer.Ordinal).Count());
            Assert.Contains(ItemNameCandidates.Normalize(subject.Label), real);
            var realWrong = subject.WrongLabels.Count(label => real.Contains(ItemNameCandidates.Normalize(label)));
            switch (subject.Mode)
            {
                case ItemNameMode.Misspelling:
                    Assert.Equal(0, realWrong);
                    break;
                case ItemNameMode.LookAlike:
                    Assert.Equal(3, realWrong);
                    break;
                default:
                    Assert.InRange(realWrong, 1, 2);
                    break;
            }

            if (!subject.IsCurated)
            {
                Assert.Equal(PopularityTier.Known, subject.Item.Tier);
            }
        }
    }

    [Fact]
    public void On_the_real_catalog_generated_misspellings_follow_the_rules()
    {
        var catalog = RealCatalog.Value;
        foreach (var subject in Build(catalog, RealList()).Subjects.Where(subject => !subject.IsCurated))
        {
            foreach (var wrong in subject.WrongLabels.Where(label => !catalog.Items.Any(item => ItemNameCandidates.LabelOf(item) == label)))
            {
                Assert.InRange(ItemNameCandidates.Distance(wrong, subject.Label), 1, 2);
            }
        }
    }

    // ---- Who can be the subject ----

    [Theory]
    [InlineData("Designated marksman rifle", "Springfield Armory M1A 7.62x51 rifle", true)]
    [InlineData("Food", "Can of herring", true)]
    [InlineData("Headset", "Safariland Liberator HP 2.0 Hearing Protection Headset", true)]
    [InlineData("Medical supply", "Disposable syringe", true)]
    [InlineData("Tool", "Construction measuring tape", true)]
    [InlineData("Scope", "Rail scope", false)]
    [InlineData("Scope", "Some railed scope", false)]
    [InlineData("Tool", "Key ring", false)]
    [InlineData("Electronics", "Control panel", false)]
    [InlineData("Electronics", "Dust-cover thing", false)]
    [InlineData("Barrel", "Long barrel", false)]
    [InlineData("Mask", "Balaclava", false)]
    public void Name_parts_count_only_at_the_start_of_a_word_and_denied_types_never_count(string type, string name, bool allowed) =>
        Assert.Equal(allowed, ItemNameTypes.IsAllowed(type, name));

    [Fact]
    public void The_file_can_deny_more_types_and_name_parts()
    {
        var list = List("""{ "deniedTypes": ["Food"], "deniedNameParts": ["Killa"], "entries": [] }""");
        Assert.False(list.IsAllowed(Item("Food", "Can of sprats")));
        Assert.False(list.IsAllowed(Item("Helmet", "Maska-1SCh bulletproof helmet (Killa Edition)")));
        Assert.True(list.IsAllowed(Item("Info item", "Video cassette with the Cyborg Killer movie")));
        Assert.True(list.IsAllowed(Item("Drink", "Can of RatCola soda")));
    }

    [Fact]
    public void Only_known_items_of_allowed_types_with_a_clean_picture_are_asked_automatically()
    {
        var known = Item("Valuable", "Golden rooster figurine", "Rooster");
        var familiar = Item("Valuable", "Raven figurine", "Raven", PopularityTier.Familiar);
        var noPicture = Item("Valuable", "Wooden clock", "Clock");
        var mount = Item("Mount", "Burris AR-P.E.P.R. 30mm ring scope mount", "PEPR");
        var catalog = new QuestionCatalog([known, familiar, noPicture, mount], [])
        {
            CleanImages = new Dictionary<long, string> { [known.PageId] = "a", [familiar.PageId] = "b", [mount.PageId] = "c" }
        };

        var subjects = Build(catalog).Subjects;
        Assert.Equal([known.PageId], subjects.Select(subject => subject.Item.PageId));
    }

    [Fact]
    public void Colour_variants_and_shared_short_names_are_never_asked_automatically()
    {
        var black = Item("Helmet", "Galvion Caiman Hybrid helmet (Grey)", "Caiman");
        var multicam = Item("Helmet", "Galvion Caiman Hybrid helmet (MultiCam)", "Caiman");
        var mdr556 = Item("Assault rifle", "Desert Tech MDR 5.56x45 assault rifle", "MDR");
        var mdr762 = Item("Assault rifle", "Desert Tech MDR 7.62x51 assault rifle", "MDR");
        var wd100 = Item("Flammable material", "WD-40 (100ml)", "WD-40");
        var wd400 = Item("Flammable material", "WD-40 (400ml)", "WD-40");
        var thermite = Item("Flammable material", "Can of thermite", "Thermite");

        var subjects = Build(Catalog(black, multicam, mdr556, mdr762, wd100, wd400, thermite)).Subjects;
        Assert.Equal([thermite.PageId], subjects.Select(subject => subject.Item.PageId));
    }

    [Fact]
    public void A_weapon_never_asked_when_another_differs_only_by_caliber_and_never_shown_as_its_look_alike()
    {
        var vector9 = Item("Submachine gun", "TDI KRISS Vector Gen.2 9x19 submachine gun", "Vector 9x19");
        var vector45 = Item("Submachine gun", "TDI KRISS Vector Gen.2 .45 ACP submachine gun", "Vector .45ACP");

        Assert.Empty(Build(Catalog(vector9, vector45)).Subjects);
        Assert.Equal("vector", ItemNameCandidates.WithoutCaliber("Vector 9x19"));
        Assert.Equal("vector", ItemNameCandidates.WithoutCaliber("Vector .45ACP"));
        Assert.Equal("r43", ItemNameCandidates.WithoutCaliber("R43 7.62x54R"));
    }

    [Fact]
    public void A_weapon_and_its_own_suppressor_may_share_a_short_name()
    {
        var gun = Item("Assault carbine", "SR-3M 9x39 compact assault rifle", "SR-3M");
        var suppressor = Item("Suppressor", "SR-3M 9x39 sound suppressor", "SR-3M");
        var others = new[]
        {
            Item("Submachine gun", "SR-2M Veresk 9x21 submachine gun", "SR-2M"),
            Item("Pistol", "Invented SR-3K pistol", "SR-3K"),
            Item("Designated marksman rifle", "Invented SR-4M rifle", "SR-4M")
        };

        var subject = Assert.Single(Build(Catalog([gun, suppressor, .. others])).Subjects, subject => subject.Item == gun);
        Assert.Equal(ItemNameMode.LookAlike, subject.Mode);
        Assert.Equal(["SR-2M", "SR-3K", "SR-4M"], subject.WrongLabels);
    }

    // ---- The look-alike finder ----

    [Fact]
    public void Weapons_get_the_nearest_short_names_of_any_weapon_type_but_never_another_kind()
    {
        var subject = Item("Assault rifle", "Kalashnikov AK-74 5.45x39 assault rifle", "AK-74");
        var candidates = new[]
        {
            Item("Assault rifle", "Kalashnikov AK-74M 5.45x39 assault rifle", "AK-74M"),
            Item("Assault rifle", "Kalashnikov AKS-74 5.45x39 assault rifle", "AKS-74", PopularityTier.Obscure),
            Item("Light machine gun", "RPK-16 5.45x39 light machine gun", "AK-47"),
            Item("Assault rifle", "Kalashnikov AK-12 5.45x39 assault rifle", "AK-12"),
            Item("Suppressor", "AK-74 Hexagon 5.45x39 sound suppressor", "AK-74 S"),
            Item("Assault rifle", "Far away rifle", "QBZ-191")
        };

        var built = Assert.Single(Build(Catalog([subject, .. candidates])).Subjects, entry => entry.Item == subject);
        Assert.Equal(["AK-74M", "AKS-74", "AK-47"], built.WrongLabels);
    }

    [Fact]
    public void Other_items_get_look_alikes_only_when_they_also_share_a_word_of_the_name()
    {
        var subject = Item("Electronics", "Ultraviolet lamp", "UV Lamp");
        var lamp = Item("Electronics", "Energy-saving lamp", "ES Lamp");
        var chance = Item("Electronics", "Universal device", "UV Lump");

        var built = Assert.Single(Build(Catalog(subject, lamp, chance)).Subjects, entry => entry.Item == subject);
        Assert.Equal(ItemNameMode.Mixed, built.Mode);
        Assert.Equal("Energy-saving lamp", built.WrongLabels[0]);
        Assert.DoesNotContain("Universal device", built.WrongLabels);
    }

    [Fact]
    public void A_short_weapon_name_needs_three_look_alikes_and_a_long_one_is_filled_up_with_misspellings()
    {
        var pkp = Item("Light machine gun", "Kalashnikov PKP 7.62x54R infantry machine gun", "PKP");
        var pkm = Item("Light machine gun", "Kalashnikov PKM 7.62x54R machine gun", "PKM");
        var raptor = Item("Assault rifle", "Aklys Defense Velociraptor .300 Blackout assault rifle", "Velociraptor");
        var raptorish = Item("Assault rifle", "Velocirapter X", "Velocirapter");

        var subjects = Build(Catalog(pkp, pkm, raptor, raptorish)).Subjects;
        Assert.DoesNotContain(subjects, subject => subject.Item == pkp);
        var built = Assert.Single(subjects, subject => subject.Item == raptor);
        Assert.Equal(ItemNameMode.Mixed, built.Mode);
        Assert.Equal("Velocirapter", built.WrongLabels[0]);
        Assert.All(built.WrongLabels.Skip(1), label => Assert.InRange(ItemNameCandidates.Distance(label, "Velociraptor"), 1, 2));
    }

    // ---- Misspellings ----

    [Theory]
    [InlineData("Ophthalmoscope", "swap", "Ophthalmoscpoe")]
    [InlineData("Repellent", "double", "Reppellent")]
    [InlineData("Repellent", "drop", "Repelent")]
    [InlineData("Tetriz", "vowel", "Tetryz")]
    [InlineData("Majaica", "vowel", "Mejaica")]
    [InlineData("Tamatthi", "vowel", "Tamatthy")]
    [InlineData("Kolpak", "vowel", "Kulpak")]
    [InlineData("COFDM", "confusable", "CQFDM")]
    [InlineData("QDSS", "confusable", "ODSS")]
    [InlineData("Crickent", "confusable", "Krickent")]
    [InlineData("Tarker", "confusable", "Tarcer")]
    [InlineData("Ophthalmoscope", "confusable", "Ofthalmoscope")]
    [InlineData("Vortex", "confusable", "Vorteks")]
    public void Every_misspelling_rule_makes_its_mistake(string word, string rule, string expected) =>
        Assert.Contains((rule, expected), ItemNameCandidates.SpellingVariants(word));

    [Fact]
    public void Misspellings_keep_the_first_and_last_letter_double_no_vowel_and_never_turn_f_into_ph()
    {
        var variants = ItemNameCandidates.SpellingVariants("Shift").ToArray();
        Assert.DoesNotContain(variants, variant => variant.Word == "Shipht" || variant.Word == "hSift" || variant.Word == "Shitf");
        Assert.DoesNotContain(variants, variant => variant.Rule == "double" && variant.Word == "Shiift");
        Assert.Contains(("drop", "Shft"), variants);
        Assert.True(ItemNameCandidates.MakesARudeWord("Shift", "Shit"));
        Assert.False(ItemNameCandidates.MakesARudeWord("Shift", "Shft"));
        Assert.DoesNotContain("Fortis Shit tactical foregrip", ItemNameCandidates.Misspell(
            "Fortis Shift tactical foregrip", 20, _ => false, word => word == "shift" ? 1 : 50));
    }

    [Fact]
    public void A_misspelling_is_one_or_two_edits_away_never_a_real_name_and_never_changes_by_itself()
    {
        var real = new HashSet<string>(StringComparer.Ordinal) { ItemNameCandidates.Normalize("Opthalmoscope") };
        string[] Run() => ItemNameCandidates.Misspell(
            "Ophthalmoscope", 3, name => real.Contains(ItemNameCandidates.Normalize(name)), _ => 1).ToArray();

        var first = Run();
        Assert.Equal(3, first.Length);
        Assert.Equal(first, Run());
        Assert.DoesNotContain("Opthalmoscope", first);
        Assert.All(first, wrong => Assert.InRange(ItemNameCandidates.Distance(wrong, "Ophthalmoscope"), 1, 2));
        Assert.Equal(3, first.Distinct().Count());
    }

    [Fact]
    public void The_most_distinctive_word_is_misspelled_never_a_common_one_or_one_in_brackets()
    {
        var counts = new Dictionary<string, int>
        {
            ["sound"] = 90, ["suppressor"] = 90, ["illusion"] = 1, ["press"] = 1, ["armor"] = 50, ["bnti"] = 20, ["body"] = 40
        };
        var illusion = ItemNameCandidates.Misspell(
            "AAC Illusion 9 9x19 sound suppressor", 3, _ => false, word => counts.GetValueOrDefault(word));
        Assert.All(illusion, wrong => Assert.EndsWith(" 9 9x19 sound suppressor", wrong));
        Assert.Empty(ItemNameCandidates.Misspell("AK-12 5.45x39 sound suppressor", 3, _ => false, word => counts.GetValueOrDefault(word)));
        Assert.Empty(ItemNameCandidates.Misspell("BNTI body armor (Press)", 3, _ => false, word => counts.GetValueOrDefault(word)));
    }

    [Fact]
    public void A_generated_misspelling_is_never_a_real_name_over_a_whole_catalog()
    {
        // "Can of sprats" could become "Can of spratts", which is made real here.
        var sprats = Item("Food", "Can of sprats", "Sprats");
        var trap = Item("Other", "Can of spratts", "Spratts", PopularityTier.Obscure);
        var subjects = Build(Catalog(sprats, trap)).Subjects;
        var built = Assert.Single(subjects, subject => subject.Item == sprats);
        Assert.DoesNotContain("Can of spratts", built.WrongLabels);
    }

    // ---- The file ----

    [Fact]
    public void Curated_entries_win_over_automatic_ones_and_may_be_familiar_or_obscure()
    {
        var subject = Item("Valuable", "Golden rooster figurine", "Rooster");
        var raven = Item("Valuable", "Raven figurine", "Raven", PopularityTier.Obscure);
        var cat = Item("Valuable", "Cat figurine", "Cat");
        var horse = Item("Valuable", "Horse figurine", "Horse");
        var list = List("""
            {
              "entries": [
                { "item": "Raven figurine", "misspellings": ["Ravven figurine", "Raven figurin", "Ravon figurine"] },
                { "item": "Golden rooster figurine", "lookAlikes": ["Raven figurine", "Cat figurine", "Horse figurine"] }
              ]
            }
            """);

        var subjects = Build(Catalog(subject, raven, cat, horse), list).Subjects;
        var rooster = Assert.Single(subjects, entry => entry.Item == subject);
        Assert.True(rooster.IsCurated);
        Assert.Equal(ItemNameMode.LookAlike, rooster.Mode);
        Assert.Equal(["Raven figurine", "Cat figurine", "Horse figurine"], rooster.WrongLabels);
        Assert.True(Assert.Single(subjects, entry => entry.Item == raven).IsCurated);
    }

    [Fact]
    public void A_curated_name_that_matches_nothing_warns_and_a_bad_wrong_answer_is_replaced_by_a_misspelling()
    {
        var watch = Item("Valuable", "Roler Submariner gold wrist watch", "Roler");
        var real = Item("Valuable", "Rolex Submariner gold wrist watch", "Rolex", PopularityTier.Obscure);
        var list = List("""
            {
              "entries": [
                { "item": "No such thing", "misspellings": ["No such thin", "No sutch thing", "Noo such thing"] },
                {
                  "item": "Roler Submariner gold wrist watch",
                  "lookAlikes": ["Invented watch"],
                  "misspellings": ["Rolex Submariner gold wrist watch", "Roller Submariner gold wrist watch"]
                }
              ]
            }
            """);

        var built = Build(Catalog(watch, real), list);
        Assert.Contains(built.Warnings, warning => warning.Contains("\"No such thing\" matches no item"));
        Assert.Contains(built.Warnings, warning => warning.Contains("\"Invented watch\" matches no item"));
        Assert.Contains(built.Warnings, warning => warning.Contains("\"Rolex Submariner gold wrist watch\" is a real name"));
        var subject = Assert.Single(built.Subjects, entry => entry.Item == watch);
        Assert.Equal(ItemNameMode.Misspelling, subject.Mode);
        Assert.Equal("Roller Submariner gold wrist watch", subject.WrongLabels[0]);
        Assert.Equal(3, subject.WrongLabels.Count);
        Assert.DoesNotContain("Rolex Submariner gold wrist watch", subject.WrongLabels);
    }

    [Fact]
    public void A_curated_name_finds_colour_variants_and_the_picture_picks_one()
    {
        var black = Item("Headset", "Peltor ComTac VI headset (Black)", "ComTac VI");
        var green = Item("Headset", "Peltor ComTac VI headset (Ranger Green)", "ComTac VI", pageId: 1);
        var two = Item("Headset", "Peltor ComTac II headset (OD Green)", "ComTac II");
        var four = Item("Headset", "Peltor ComTac IV Hybrid headset (Coyote Brown)", "ComTac IV");
        var five = Item("Headset", "Peltor ComTac V headset (OD Green)", "ComTac V");
        const string entries = """
            "lookAlikes": ["Peltor ComTac II headset", "Peltor ComTac IV Hybrid headset", "Peltor ComTac V headset"]
            """;

        var byName = Build(Catalog(black, green, two, four, five),
            List($$"""{ "entries": [ { "item": "Peltor ComTac VI headset", {{entries}} } ] }"""));
        var curated = Assert.Single(byName.Subjects, subject => subject.IsCurated);
        Assert.Equal(green, curated.Item);
        Assert.Equal("Peltor ComTac VI headset", curated.Label);
        Assert.DoesNotContain(byName.Subjects, subject => subject.Item == black);

        var byPicture = Build(Catalog(black, green, two, four, five),
            List($$"""{ "entries": [ { "item": "Peltor ComTac VI headset", "picture": "Peltor ComTac VI headset (Black)", {{entries}} } ] }"""));
        Assert.Equal(black, Assert.Single(byPicture.Subjects, subject => subject.IsCurated).Item);
    }

    [Fact]
    public void A_curated_item_without_a_clean_picture_is_skipped_and_an_excluded_one_too()
    {
        var watch = Item("Valuable", "Roler Submariner gold wrist watch", "Roler");
        var clock = Item("Valuable", "Wooden clock", "Clock");
        var catalog = new QuestionCatalog([watch, clock], []) { CleanImages = new Dictionary<long, string> { [clock.PageId] = "x" } };
        var list = List("""
            {
              "excludedItems": ["Wooden clock"],
              "entries": [ { "item": "Roler Submariner gold wrist watch", "misspellings": ["Rolex", "Roller", "Rolerr"] } ]
            }
            """);

        var built = Build(catalog, list);
        Assert.Empty(built.Subjects);
        Assert.Contains(built.Skipped, line => line.Contains("no clean picture"));
        Assert.Empty(built.Warnings);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{ "entry": [] }""")]
    [InlineData("""{ "entries": {} }""")]
    [InlineData("""{ "entries": [ { "misspellings": ["a", "b", "c"] } ] }""")]
    [InlineData("""{ "entries": [ { "item": "Bolts", "lookAlikes": ["Screw nuts", "Pack of nails"] } ] }""")]
    [InlineData("""{ "entries": [ { "item": "Bolts", "lookAlikes": ["Screw nuts", "Pack of nails", "Pack of screws", "Nuts"] } ] }""")]
    [InlineData("""{ "entries": [ { "item": "Bolts", "misspellings": ["Bolts", "Bols", "Bollts"] } ] }""")]
    [InlineData("""{ "entries": [ { "item": "Bolts", "misspellings": ["Blots", "B-olts x", "b olts x"] } ] }""")]
    [InlineData("""{ "entries": [ { "item": "Bolts", "misspellings": ["Blots", 3, "Bols"] } ] }""")]
    [InlineData("""{ "entries": [ { "item": "Bolts", "colour": "red", "misspellings": ["Blots", "Bolst", "Bols"] } ] }""")]
    [InlineData("""{ "deniedTypes": "Food" }""")]
    [InlineData("""{ "entries": [ """)]
    public void A_malformed_file_is_refused(string json) =>
        Assert.ThrowsAny<Exception>(() => ItemNameList.Parse(json));

    [Fact]
    public void A_malformed_file_names_the_file_when_loaded()
    {
        var path = Path.Combine(Path.GetTempPath(), $"item-names-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """{ "entries": [ { "item": "Bolts" } ] }""");
        try
        {
            var exception = Assert.Throws<InvalidDataException>(() => ItemNameList.Load(path));
            Assert.Contains(path, exception.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ---- The question ----

    [Fact]
    public void The_question_shows_the_clean_picture_no_item_name_and_text_answers_with_the_full_name_at_the_reveal()
    {
        var gun = Item("Assault rifle", "Kalashnikov AKS-74U 5.45x39 assault rifle", "AKS-74U");
        var others = new[]
        {
            Item("Assault rifle", "Kalashnikov AKS-74UN 5.45x39 assault rifle", "AKS-74UN"),
            Item("Assault rifle", "Kalashnikov AKS-74UB 5.45x39 assault rifle", "AKS-74UB"),
            Item("Assault rifle", "Kalashnikov AKS-74 5.45x39 assault rifle", "AKS-74")
        };
        var source = new ItemNameSource(new ItemNameSettings(ItemNameList.Empty));
        var kinds = Assert.Single(source.CreateGroups(Catalog([gun, .. others]))).Kinds;
        Assert.Equal(["look-alike", "misspelling"], kinds.Select(kind => kind.Name));
        var lookAlike = kinds[0];

        for (var subject = 0; subject < lookAlike.PoolSize; subject++)
        {
            for (var seed = 0; seed < 8; seed++)
            {
                var question = lookAlike.Ask(subject, new Random(seed))!;
                Assert.Equal(ItemNameSource.QuestionText, question.Question);
                Assert.Null(question.ItemName);
                Assert.Null(question.QuestionItemPageId);
                Assert.Null(question.Recipe);
                Assert.Matches(@"^clean:\d+$", question.QuestionImageKey!);
                Assert.Equal(4, question.Answers.Count);
                Assert.All(question.Answers, answer => Assert.Null(answer.ItemPageId));
                Assert.All(question.Answers, answer => Assert.Null(answer.ImageKey));
                var right = question.Answers[question.CorrectAnswerIndex];
                Assert.Equal(1, question.Answers.Count(answer => answer.RevealDetail is not null));
                Assert.StartsWith("Kalashnikov " + right.Label + " ", right.RevealDetail);
                if (right.Label == "AKS-74U")
                {
                    Assert.Equal(ExtraImageSync.KeyFor(gun.PageId), question.QuestionImageKey);
                }
            }
        }
    }

    [Fact]
    public void Two_subjects_are_two_questions_in_one_hour()
    {
        var source = new ItemNameSource(new ItemNameSettings(ItemNameList.Empty));
        var catalog = Catalog(Item("Food", "Can of sprats", "Sprats"), Item("Food", "Can of thermite", "Thermite"));
        var kind = source.CreateGroups(catalog).Single().Kinds.Single(kind => kind.Name == "misspelling");
        Assert.Equal(2, kind.PoolSize);
        Assert.NotEqual(kind.Ask(0, new Random(1))!.Identity, kind.Ask(1, new Random(1))!.Identity);
    }

    [Fact]
    public void An_item_whose_clean_picture_file_is_missing_is_not_asked()
    {
        var directory = Directory.CreateTempSubdirectory("item-names-");
        try
        {
            var there = Item("Food", "Can of sprats", "Sprats");
            var gone = Item("Food", "Can of thermite", "Thermite");
            File.WriteAllBytes(Path.Combine(directory.FullName, $"{there.PageId}-clean.webp"), [1]);
            var settings = new ItemNameSettings(ItemNameList.Empty, directory.FullName);

            var subjects = ItemNameSource.Candidates(Catalog(there, gone), settings).Subjects;
            Assert.Equal([there.PageId], subjects.Select(subject => subject.Item.PageId));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Warnings_of_the_file_go_to_the_logger()
    {
        var warnings = new List<string>();
        var list = List("""{ "entries": [ { "item": "No such thing", "misspellings": ["No such thin", "No sutch thing", "Noo such thing"] } ] }""");
        new ItemNameSource(new ItemNameSettings(list, Warn: warnings.Add)).CreateGroups(Catalog());
        Assert.Contains(warnings, warning => warning.StartsWith("item-names.json:", StringComparison.Ordinal)
            && warning.Contains("matches no item"));
    }
}
