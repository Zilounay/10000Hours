using System.Text.Json;
using TenThousandHours.Questions;
using TenThousandHours.Questions.Sources;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>
/// "What do these components craft into?" and its invalid crafts (T50, plan 3.4), on a made-up Workbench and on the
/// craft feed fixture. Equality with a real craft is checked here on its own (feed ID â†’ count and page â†’ count), not
/// with the generator's keys.
/// </summary>
public sealed class InvalidCraftTests
{
    private const string Electronics = "Electronics";
    private const string Building = "Building materials";
    private const string Household = "Household goods";
    private const long ToolA = 50;
    private const long ToolB = 51;
    private const long LavatoryOnlyPart = 60;
    private const long UnusedPart = 61;
    private const long Gizmo = 70;
    private const long OtherGizmo = 71;
    private const long LongNamed = 80;
    private const long LongNamedNoShort = 81;
    private const long MedPart = 90;
    private const long RemovedLong = 91;
    private const long ShownLong = 92;

    private readonly List<QuizItem> _items = [];
    private readonly List<QuizCraft> _crafts = [];

    public InvalidCraftTests()
    {
        // Inputs 1-6 electronics, 7-12 building materials, 13-18 household goods; two tools; products 100-123.
        for (var page = 1; page <= 18; page++)
        {
            AddItem(page, $"Part {Code(page)}", page <= 6 ? Electronics : page <= 12 ? Building : Household);
        }

        AddItem(ToolA, "Tool aa", "Tools");
        AddItem(ToolB, "Tool bb", "Tools");
        AddItem(LavatoryOnlyPart, "Lavatory part", Electronics);
        AddItem(UnusedPart, "Unused part", Electronics);
        AddItem(Gizmo, "Gizmo", "Gizmos");
        AddItem(OtherGizmo, "Other thing", "Gizmos");
        AddItem(LongNamed, "Extraordinarily long item name that goes on and on forever", Household, "Longy");
        AddItem(LongNamedNoShort, "Another extraordinarily long name that has no short name", Household);
        AddItem(MedPart, "Med part", "Medical supplies");
        AddItem(RemovedLong, "Removed thing with a fairly long name here", "Long things", "Rmv");
        AddItem(ShownLong, "Shown thing with quite a long name", "Long things", "Shw");
        for (var index = 0; index < 24; index++)
        {
            AddItem(100 + index, $"Product {Code(index)}", index % 2 == 0 ? "Medical supplies" : "Valuables");
        }

        int[] counts = [1, 2, 3, 4, 5, 6, 8];
        for (var index = 0; index < 20; index++)
        {
            var items = new List<RecipeItem>
            {
                Row(1 + index % 6, counts[index % counts.Length]),
                Row(7 + (index + 1) % 6, counts[(index + 3) % counts.Length]),
                Row(13 + (index + 2) % 6, counts[(index + 5) % counts.Length])
            };
            if (index % 4 == 0)
            {
                items.Add(Row(index % 8 == 0 ? ToolA : ToolB, 1, tool: true));
            }

            _crafts.Add(Craft($"wb-{index:00}", "Workbench", 100 + index, items.ToArray()));
        }

        _crafts.Add(Craft("wb-gizmo", "Workbench", 120, Row(Gizmo, 2), Row(1, 1)));
        _crafts.Add(Craft("wb-long", "Workbench", 121, Row(LongNamed, 2), Row(2, 1)));
        _crafts.Add(Craft("wb-long-ns", "Workbench", 122, Row(LongNamedNoShort, 2)));
        _crafts.Add(Craft("lav-00", "Lavatory", 123, Row(LavatoryOnlyPart, 1), Row(3, 1)));
    }

    private static string Code(long number) => $"{(char)('a' + number / 26)}{(char)('a' + number % 26)}";

    private void AddItem(long page, string name, string type, string? shortName = null) =>
        _items.Add(new QuizItem(
            page, name, shortName, type, true, new Dictionary<string, double>(), new Dictionary<string, string>()));

    private static RecipeItem Row(long page, double count, bool tool = false) =>
        new($"feed-{page}", page, count, Tool: tool);

    private static QuizCraft Craft(string id, string station, long product, params RecipeItem[] items) =>
        new(id, station.ToLowerInvariant(), station, 1, 3600, items, new RecipeItem($"feed-{product}", product, 1), [], null, [])
        {
            Usable = true
        };

    private QuizCraft Get(string id) => _crafts.Single(craft => craft.Id == id);

    private InvalidCrafts Invalid(IEnumerable<QuizCraft>? crafts = null) =>
        new((crafts ?? _crafts).ToArray(), _items.ToDictionary(item => item.PageId));

    /// <summary>Without the two crafts whose items have very long names, so every reveal text has the full names.</summary>
    private InvalidCrafts WithoutLongNames() => Invalid(_crafts.Where(craft => !craft.Id.StartsWith("wb-long", StringComparison.Ordinal)));

    private QuestionCatalog Catalog(params QuizCraft[] extra) => new(_items, []) { Crafts = [.. _crafts, .. extra] };

    private static QuestionKind CraftInto(QuestionCatalog catalog) =>
        new CraftSource().CreateGroups(catalog).Single(group => group.Name == "Workbench").Kinds.Single(kind => kind.Name == "craft-into");

    private string NameOf(long? page) => _items.Single(item => item.PageId == page).Name;

    // ---- independent equality ----

    private static Dictionary<string, double> Multiset(IEnumerable<RecipeItem> items, Func<RecipeItem, string> id) =>
        items.GroupBy(id).ToDictionary(group => group.Key, group => group.Sum(item => item.Count));

    private static bool Same(Dictionary<string, double> left, Dictionary<string, double> right) =>
        left.Count == right.Count
        && left.All(entry => right.TryGetValue(entry.Key, out var count) && Math.Abs(count - entry.Value) < 1e-9);

    private static string ByFeed(RecipeItem item) => item.FeedItemId;

    private static string ByPage(RecipeItem item) => item.PageId?.ToString() ?? "feed " + item.FeedItemId;

    private static bool EqualsAnyCraft(IEnumerable<RecipeItem> items, IEnumerable<QuizCraft> all)
    {
        var list = items.ToArray();
        return all.Any(craft =>
            Same(Multiset(list, ByFeed), Multiset(craft.Items, ByFeed))
            || Same(Multiset(list, ByPage), Multiset(craft.Items, ByPage)));
    }

    /// <summary>The recipe shown, as (page, count, tool), against a craft's items.</summary>
    private static bool Shows(IReadOnlyList<RecipePart> recipe, IReadOnlyList<RecipeItem> items) =>
        recipe.Count == items.Count
        && recipe.Zip(items).All(pair =>
            pair.First.ItemPageId == pair.Second.PageId
            && pair.First.Count == (int)pair.Second.Count
            && pair.First.IsTool == pair.Second.Tool);

    // ---- the mutations ----

    [Fact]
    public void Count_changes_one_consumed_input_by_one_or_doubles_it_never_to_zero_and_never_a_tool()
    {
        var invalid = Invalid();
        var craft = Get("wb-00"); // 1x, 4x, 6x and a tool
        var seen = new HashSet<string>();
        for (var seed = 0; seed < 50; seed++)
        {
            var result = invalid.Mutate(craft, CraftMutation.Count, new Random(seed));
            Assert.NotNull(result);
            Assert.Equal(CraftMutation.Count, result.Mutation);
            Assert.Equal(craft.Items.Count, result.Items.Count);
            var changed = Enumerable.Range(0, craft.Items.Count).Where(index => result.Items[index] != craft.Items[index]).ToArray();
            var index = Assert.Single(changed);
            var before = craft.Items[index];
            var after = result.Items[index];
            Assert.False(before.Tool);
            Assert.Equal(before.PageId, after.PageId);
            Assert.Contains(after.Count, new[] { before.Count + 1, before.Count - 1, before.Count * 2 });
            Assert.True(after.Count >= 1);
            Assert.NotEqual(before.Count, after.Count);
            Assert.Equal($"Needs {before.Count}x {NameOf(before.PageId)}, not {after.Count}x", result.Detail);
            seen.Add($"{index}:{after.Count - before.Count}");
        }

        Assert.True(seen.Count >= 4, "the input and the change are chosen at random");
    }

    [Fact]
    public void Swap_replaces_one_item_by_another_of_its_type_that_the_station_uses_keeping_count_and_tool()
    {
        var invalid = WithoutLongNames();
        var workbenchInputs = _crafts.Where(craft => craft.Station == "Workbench").SelectMany(craft => craft.Items).Select(item => item.PageId).ToHashSet();
        var swappedTool = false;
        foreach (var craft in _crafts.Where(craft => craft.Id.StartsWith("wb-0", StringComparison.Ordinal)))
        {
            for (var seed = 0; seed < 30; seed++)
            {
                var result = invalid.Mutate(craft, CraftMutation.Swap, new Random(seed));
                Assert.NotNull(result);
                var index = Assert.Single(Enumerable.Range(0, craft.Items.Count), i => result.Items[i] != craft.Items[i]);
                var before = craft.Items[index];
                var after = result.Items[index];
                var beforeItem = _items.Single(item => item.PageId == before.PageId);
                var afterItem = _items.Single(item => item.PageId == after.PageId);
                Assert.Equal(beforeItem.Type, afterItem.Type);
                Assert.DoesNotContain(after.PageId, craft.Items.Select(item => item.PageId));
                Assert.NotEqual(beforeItem.VariantKey, afterItem.VariantKey);
                Assert.Equal((before.Count, before.Tool), (after.Count, after.Tool));
                // Items of this station come first: never the Lavatory's part or one no craft uses.
                Assert.Contains(after.PageId, workbenchInputs);
                Assert.Equal($"Needs {beforeItem.Name}, not {afterItem.Name}", result.Detail);
                swappedTool |= before.Tool;
            }
        }

        Assert.True(swappedTool, "a tool can be swapped too");
    }

    [Fact]
    public void Swap_falls_back_to_any_catalog_item_of_the_type_when_no_craft_uses_one()
    {
        var invalid = Invalid();
        var craft = Get("wb-gizmo");
        var swaps = Enumerable.Range(0, 40)
            .Select(seed => invalid.Mutate(craft, CraftMutation.Swap, new Random(seed))!)
            .Where(result => result.Items[0].PageId != Gizmo)
            .ToList();
        Assert.NotEmpty(swaps);
        Assert.All(swaps, result =>
        {
            Assert.Equal(OtherGizmo, result.Items[0].PageId);
            Assert.False(invalid.IsReal(result.Items));
            Assert.Equal("Needs Gizmo, not Other thing", result.Detail);
        });
    }

    [Fact]
    public void Drop_removes_one_item_only_from_recipes_of_three_or_more()
    {
        var invalid = Invalid();
        var craft = Get("wb-01"); // three inputs
        for (var seed = 0; seed < 20; seed++)
        {
            var result = invalid.Mutate(craft, CraftMutation.Drop, new Random(seed))!;
            Assert.Equal(2, result.Items.Count);
            var removed = Assert.Single(craft.Items, item => !result.Items.Contains(item));
            Assert.Equal(craft.Items.Where(item => item != removed), result.Items);
            Assert.Equal($"Missing: {NameOf(removed.PageId)}", result.Detail);
        }

        Assert.Null(invalid.Mutate(Get("wb-gizmo"), CraftMutation.Drop, new Random(1)));
    }

    [Fact]
    public void Add_puts_in_one_item_the_station_uses_and_never_makes_more_than_seven()
    {
        var invalid = WithoutLongNames();
        var workbench = _crafts.Where(craft => craft.Station == "Workbench").SelectMany(craft => craft.Items).ToArray();
        var craft = Get("wb-01");
        for (var seed = 0; seed < 30; seed++)
        {
            var result = invalid.Mutate(craft, CraftMutation.Add, new Random(seed))!;
            Assert.Equal(craft.Items.Count + 1, result.Items.Count);
            var added = Assert.Single(result.Items, item => !craft.Items.Contains(item));
            Assert.DoesNotContain(added.PageId, craft.Items.Select(item => item.PageId));
            Assert.Contains(workbench, item => item.PageId == added.PageId && item.Count == added.Count && item.Tool == added.Tool);
            Assert.NotEqual(LavatoryOnlyPart, added.PageId);
            Assert.Equal($"Not in it: {NameOf(added.PageId)}", result.Detail);
            // The real items keep their order.
            Assert.Equal(craft.Items, result.Items.Where(item => item != added));
        }

        var seven = Craft("wb-seven", "Workbench", 101, Enumerable.Range(1, 7).Select(page => Row(page, 1)).ToArray());
        Assert.Null(Invalid(_crafts.Append(seven)).Mutate(seven, CraftMutation.Add, new Random(1)));
    }

    [Fact]
    public void Reveal_texts_use_the_short_name_when_the_full_one_is_too_long_and_never_pass_60_characters()
    {
        var invalid = Invalid();
        var result = invalid.Mutate(Get("wb-long"), CraftMutation.Count, new Random(3))!;
        Assert.NotNull(result);
        Assert.True(result.Detail.Length <= InvalidCrafts.MaxDetailLength);
        if (result.Items[0] != Get("wb-long").Items[0])
        {
            Assert.Matches(@"^Needs 2x Longy, not \d+x$", result.Detail);
        }

        // No short name and too long: the change cannot be told, so it is not made.
        Assert.Null(invalid.Mutate(Get("wb-long-ns"), CraftMutation.Count, new Random(1)));

        // The item the recipe shows keeps its full name; the one that was taken out gets its short name.
        var swapped = Craft("wb-swap-long", "Workbench", 105, Row(RemovedLong, 1));
        var withLong = Invalid(_crafts.Append(swapped).Append(Craft("wb-has-long", "Workbench", 106, Row(ShownLong, 1), Row(1, 1))));
        Assert.Equal(
            "Needs Rmv, not Shown thing with quite a long name",
            withLong.Mutate(swapped, CraftMutation.Swap, new Random(1))!.Detail);

        foreach (var craft in _crafts)
        {
            for (var seed = 0; seed < 50; seed++)
            {
                if (invalid.Create(craft, new Random(seed)) is { } created)
                {
                    Assert.InRange(created.Detail.Length, 1, InvalidCrafts.MaxDetailLength);
                }
            }
        }
    }

    // ---- verification, retry, fallback ----

    [Fact]
    public void A_change_that_gives_a_real_craft_anywhere_is_retried_even_a_quest_edition_or_other_station_craft()
    {
        // wb-03 is 4x, 8x and 2x of three parts. Its neighbours exist at other stations, never asked about.
        var craft = Get("wb-03");
        RecipeItem[] With(int index, double count) =>
            craft.Items.Select((item, i) => i == index ? item with { Count = count } : item).ToArray();
        var traps = new[]
        {
            Craft("booze-quest", "Booze Generator", 110, With(0, 5)) with { QuestItemIds = ["quest"] },
            Craft("med-edition", "Medstation", 111, With(0, 3)) with { GameEditions = ["edge_of_darkness"] },
            Craft("lav-other", "Lavatory", 112, With(1, 9)),
            Craft("nut-other", "Nutrition Unit", 113, With(2, 1)) with { Level = 3 },
            Craft("water-fraction", "Water Collector", 114, With(0, 0.66))
        };
        var all = _crafts.Concat(traps).ToArray();
        var invalid = Invalid(all);

        var unverifiedReal = 0;
        for (var seed = 0; seed < 400; seed++)
        {
            if (invalid.Mutate(craft, CraftMutation.Count, new Random(seed)) is { } raw && EqualsAnyCraft(raw.Items, all))
            {
                unverifiedReal++;
            }

            if (invalid.Create(craft, new Random(seed)) is { } created)
            {
                Assert.False(EqualsAnyCraft(created.Items, all), $"seed {seed}: {created.Detail}");
            }
        }

        Assert.True(unverifiedReal > 20, "the traps are hit before the check");
    }

    [Fact]
    public void After_five_failed_changes_there_is_no_invalid_recipe_and_the_turn_asks_the_valid_question()
    {
        // S = 1x X + 1x Y. Every change of it is a real craft: X 2x, Y 2x, + Z (Z is the only other input of the
        // station). X and Y have types of their own, so nothing can be swapped in. 15 more crafts make a group.
        var items = new List<QuizItem>
        {
            new(1, "Thing x", null, "Type x", true, new Dictionary<string, double>(), new Dictionary<string, string>()),
            new(2, "Thing y", null, "Type y", true, new Dictionary<string, double>(), new Dictionary<string, string>()),
            new(3, "Thing z", null, "Type z", true, new Dictionary<string, double>(), new Dictionary<string, string>())
        };
        for (var index = 0; index < 20; index++)
        {
            items.Add(new QuizItem(
                100 + index, $"Made {Code(index)}", null, "Made", true, new Dictionary<string, double>(), new Dictionary<string, string>()));
        }

        var subject = Craft("s", "Workbench", 100, Row(1, 1), Row(2, 1));
        var crafts = new List<QuizCraft>
        {
            subject,
            Craft("x2", "Workbench", 101, Row(1, 2), Row(2, 1)),
            Craft("y2", "Workbench", 102, Row(1, 1), Row(2, 2)),
        };
        for (var index = 0; index < 15; index++)
        {
            crafts.Add(Craft($"filler-{index}", "Workbench", 103 + index, Row(1, 1), Row(2, 1), Row(3, 1)));
        }

        var invalid = new InvalidCrafts(crafts, items.ToDictionary(item => item.PageId));
        for (var seed = 0; seed < 200; seed++)
        {
            Assert.Null(invalid.Create(subject, new Random(seed)));
        }

        Assert.NotNull(invalid.Create(crafts[1], new Random(1))); // x2 has changes that are no craft (3x, 4x X)

        var kind = CraftInto(new QuestionCatalog(items, []) { Crafts = crafts });
        Assert.Equal(3, kind.PoolSize); // the fillers share their recipe
        var asked = 0;
        for (var index = 0; index < kind.PoolSize; index++)
        {
            for (var seed = 0; seed < 200; seed++)
            {
                var question = kind.Ask(index, new Random(seed))!;
                if (Shows(question.Recipe!, subject.Items))
                {
                    asked++;
                    Assert.Equal("Made aa", question.Answers[question.CorrectAnswerIndex].Label);
                }
            }
        }

        Assert.Equal(200, asked);
    }

    [Fact]
    public void Every_invalid_recipe_from_the_fixture_feed_differs_from_every_craft_at_every_station()
    {
        using var fixture = new FeedFixture();
        var crafts = fixture.Crafts;
        Assert.Equal(10, crafts.Count);
        var invalid = new InvalidCrafts(crafts, fixture.Items);

        // The edition-only Medstation craft and its copy for everybody share their recipe: neither is a subject.
        Assert.False(invalid.IsUnique(crafts.Single(craft => craft.Id == "6671d4fef3bee343f5000703")));
        Assert.False(invalid.IsUnique(crafts.Single(craft => craft.Id == "66509e8c9398c9c9e10a31bb")));

        var subjects = crafts
            .Where(craft => craft.Items.Count > 0
                && craft.Items.All(item => item.PageId is not null && item.Count >= 1 && item.Count == Math.Round(item.Count)))
            .ToArray();
        Assert.True(subjects.Length >= 6);
        var made = 0;
        foreach (var craft in subjects)
        {
            for (var seed = 0; seed < 50; seed++)
            {
                if (invalid.Create(craft, new Random(seed)) is not { } created)
                {
                    continue;
                }

                made++;
                Assert.False(EqualsAnyCraft(created.Items, crafts), $"{craft.Id} seed {seed}: {created.Detail}");
                Assert.InRange(created.Items.Count, 1, QuizQuestionGenerator.MaxRecipeParts);
                Assert.InRange(created.Detail.Length, 1, InvalidCrafts.MaxDetailLength);
            }
        }

        Assert.True(made > subjects.Length * 40, $"only {made} invalid recipes");
    }

    // ---- the question ----

    [Fact]
    public void Subjects_are_crafts_whose_recipe_no_other_craft_has_anywhere_and_that_fit_in_seven_parts()
    {
        var plain = CraftInto(Catalog()).PoolSize;
        var copy = Get("wb-01");
        var eight = Craft("wb-eight", "Workbench", 105, Enumerable.Range(1, 8).Select(page => Row(page, 1)).ToArray());
        var catalog = Catalog(
            Craft("lav-copy", "Lavatory", 110, copy.Items.ToArray()) with { QuestItemIds = ["quest"] },
            eight);
        Assert.Equal(plain - 1, CraftInto(catalog).PoolSize);
    }

    [Fact]
    public void Answer_four_is_always_not_a_valid_craft_and_a_valid_recipe_crafts_into_the_right_product()
    {
        var catalog = Catalog();
        var kind = CraftInto(catalog);
        var workbench = catalog.Crafts.Where(craft => craft.Station == "Workbench").ToArray();
        var valid = 0;
        var invalid = 0;
        for (var index = 0; index < kind.PoolSize; index++)
        {
            for (var seed = 0; seed < 50; seed++)
            {
                var question = kind.Ask(index, new Random(seed * 31 + index));
                Assert.NotNull(question);
                Assert.Equal("What do these components craft into at the Workbench?", question.Question);
                Assert.Null(question.ItemName);
                Assert.Null(question.QuestionItemPageId);
                Assert.Equal(4, question.Answers.Count);
                Assert.Equal(4, question.Answers.Select(answer => answer.Label).Distinct().Count());
                Assert.Equal(InvalidCrafts.NotValidLabel, question.Answers[3].Label);
                Assert.Null(question.Answers[3].ItemPageId);
                Assert.Null(question.Answers[3].ImageKey);
                Assert.All(question.Answers.Take(3), answer => Assert.NotNull(answer.ItemPageId));
                Assert.True(QuizQuestionGenerator.HasValidRecipe(question));
                var recipe = question.Recipe!;

                if (question.CorrectAnswerIndex < 3)
                {
                    valid++;
                    Assert.Null(question.Answers[3].RevealDetail);
                    var craft = Assert.Single(catalog.Crafts, craft => Shows(recipe, craft.Items));
                    Assert.Equal(craft.Product.PageId, question.Answers[question.CorrectAnswerIndex].ItemPageId);
                    Assert.All(recipe.Zip(craft.Items), pair => Assert.Equal(NameOf(pair.Second.PageId), pair.First.Label));
                }
                else
                {
                    invalid++;
                    Assert.DoesNotContain(catalog.Crafts, craft => Shows(recipe, craft.Items));
                    var shown = recipe.Select(part => Row(part.ItemPageId!.Value, part.Count, part.IsTool));
                    Assert.False(EqualsAnyCraft(shown, catalog.Crafts));
                    Assert.InRange(question.Answers[3].RevealDetail!.Length, 1, InvalidCrafts.MaxDetailLength);
                    // The trap: one of the other answers is the product of the craft that was changed.
                    Assert.Contains(workbench, craft =>
                        question.Answers.Take(3).Any(answer => answer.ItemPageId == craft.Product.PageId)
                        && IsOneChange(craft.Items, recipe));
                }
            }
        }

        Assert.True(valid > 0 && invalid > 0);
    }

    [Fact]
    public void One_turn_in_four_is_invalid_over_1000_turns()
    {
        var kind = CraftInto(Catalog());
        var invalid = 0;
        for (var turn = 0; turn < 1000; turn++)
        {
            if (kind.Ask(turn % kind.PoolSize, new Random(turn))!.CorrectAnswerIndex == 3)
            {
                invalid++;
            }
        }

        Assert.InRange(invalid, 200, 300);
    }

    [Fact]
    public void Distractors_are_other_products_of_the_station_and_prefer_the_products_type()
    {
        var catalog = Catalog();
        var kind = CraftInto(catalog);
        var workbenchProducts = catalog.Crafts.Where(craft => craft.Station == "Workbench").Select(craft => craft.Product.PageId).ToHashSet();
        var sameType = 0;
        var total = 0;
        for (var index = 0; index < kind.PoolSize; index++)
        {
            for (var seed = 0; seed < 20; seed++)
            {
                var question = kind.Ask(index, new Random(seed))!;
                var answers = question.Answers.Take(3).Select(answer => _items.Single(item => item.PageId == answer.ItemPageId)).ToArray();
                Assert.All(answers, item => Assert.Contains(item.PageId, workbenchProducts));
                total++;
                if (answers.Select(item => item.Type).Distinct().Count() == 1)
                {
                    sameType++;
                }
            }
        }

        Assert.Equal(total, sameType);
    }

    [Fact]
    public void An_item_of_the_shown_recipe_is_never_an_answer()
    {
        // Med part is a Workbench product of the product's type, and an input of another recipe.
        var catalog = Catalog(
            Craft("wb-med", "Workbench", MedPart, Row(Gizmo, 3)),
            Craft("wb-uses-med", "Workbench", 100, Row(MedPart, 2), Row(Gizmo, 1)));
        var kind = CraftInto(catalog);
        var checkedQuestions = 0;
        for (var index = 0; index < kind.PoolSize; index++)
        {
            for (var seed = 0; seed < 50; seed++)
            {
                var question = kind.Ask(index, new Random(seed))!;
                var shown = question.Recipe!.Select(part => part.ItemPageId).ToHashSet();
                if (shown.Contains(MedPart))
                {
                    checkedQuestions++;
                }

                Assert.DoesNotContain(question.Answers, answer => answer.ItemPageId is { } page && shown.Contains(page));
            }
        }

        Assert.True(checkedQuestions > 20);
    }

    [Fact]
    public void A_craft_whose_product_is_also_an_input_or_tool_is_never_a_subject_and_no_answer_is_in_the_recipe()
    {
        var plain = CraftInto(Catalog()).PoolSize;
        var catalog = Catalog(
            Craft("wb-refill", "Workbench", MedPart, Row(MedPart, 1), Row(Gizmo, 3)),
            Craft("wb-repair", "Workbench", 101, Row(OtherGizmo, 2), Row(101, 1, tool: true)));
        var kind = CraftInto(catalog);
        Assert.Equal(plain, kind.PoolSize);
        for (var index = 0; index < kind.PoolSize; index++)
        {
            for (var seed = 0; seed < 50; seed++)
            {
                var question = kind.Ask(index, new Random(seed));
                if (question is null)
                {
                    continue;
                }

                var shown = question.Recipe!.Select(part => part.ItemPageId).ToHashSet();
                Assert.DoesNotContain(question.Answers, answer => answer.ItemPageId is { } page && shown.Contains(page));
            }
        }
    }

    /// <summary>The shown recipe is the craft with one count changed, one item swapped, one dropped or one added.</summary>
    private static bool IsOneChange(IReadOnlyList<RecipeItem> real, IReadOnlyList<RecipePart> shown)
    {
        var before = real.Select(item => (Page: item.PageId, Count: (int)item.Count)).ToList();
        var after = shown.Select(part => (Page: part.ItemPageId, part.Count)).ToList();
        if (before.Count == after.Count)
        {
            var differences = before.Zip(after).Count(pair => pair.First != pair.Second);
            return differences == 1;
        }

        var (longer, shorter) = before.Count > after.Count ? (before, after) : (after, before);
        return longer.Count == shorter.Count + 1
            && Enumerable.Range(0, longer.Count).Any(skip => longer.Where((_, index) => index != skip).SequenceEqual(shorter));
    }

    /// <summary>The craft feed fixture converted as the sync does it, with a catalog item for every matched feed item.</summary>
    private sealed class FeedFixture : IDisposable
    {
        private readonly Dictionary<string, JsonDocument> _documents = [];

        public FeedFixture()
        {
            foreach (var name in new[] { "items", "hideout", "hideout_en", "crafts" })
            {
                _documents[name] = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".json")));
            }

            var feed = TarkovFeedItems.Parse(Doc("items").GetProperty("data").GetProperty("items"));
            var refs = feed.Items
                .Where(item => !item.IsPreset && item.WikiTitle is not null)
                .OrderBy(item => item.Id, StringComparer.Ordinal)
                .Select((item, index) => new CatalogItemRef(index + 1, item.Id, item.WikiTitle + " #" + item.Id, true))
                .ToArray();
            var matcher = FeedItemMatcher.Create(feed, refs);
            Crafts = TarkovGameDataSyncClient.ConvertCrafts(Doc("crafts"), Doc("hideout"), Doc("hideout_en"), feed, matcher);

            // The type is the item's first handbook category: "Electronics", "Tools" and so on.
            Items = refs.ToDictionary(
                reference => reference.PageId,
                reference =>
                {
                    var json = feed.Get(reference.GameItemId)!.Json;
                    var type = json.GetProperty("categories").EnumerateArray().Select(category => category.GetString()).FirstOrDefault() ?? "none";
                    return new QuizItem(
                        reference.PageId,
                        feed.Get(reference.GameItemId)!.WikiTitle!,
                        null,
                        type,
                        true,
                        new Dictionary<string, double>(),
                        new Dictionary<string, string>());
                });
        }

        public IReadOnlyList<QuizCraft> Crafts { get; }

        public IReadOnlyDictionary<long, QuizItem> Items { get; }

        private JsonElement Doc(string name) => _documents[name].RootElement;

        public void Dispose()
        {
            foreach (var document in _documents.Values)
            {
                document.Dispose();
            }
        }
    }
}
