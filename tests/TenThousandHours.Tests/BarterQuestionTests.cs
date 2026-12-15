using TenThousandHours.Questions;
using TenThousandHours.Questions.Sources;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>The barter kinds (T51), on a made-up trader whose pools every kind sweeps completely.</summary>
public sealed class BarterQuestionTests
{
    private static readonly string[] Words =
    [
        "Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel", "India", "Juliet", "Kilo", "Lima",
        "Mike", "November", "Oscar", "Papa", "Quebec", "Romeo", "Sierra", "Tango", "Uniform", "Victor", "Whiskey", "Xray",
        "Ember", "Flint"
    ];

    private const string Prapor = "Prapor";
    private const string Skier = "Skier";

    private readonly List<QuizItem> _items = [];
    private readonly List<QuizBarter> _barters = [];
    private readonly QuizItem[] _inputs;
    private int _nextBarter;

    public BarterQuestionTests()
    {
        // 8 inputs and 18 offers. No name contains another, so nothing leaks by accident.
        _inputs = Words.Take(8).Select(word => AddItem($"{word} crate")).ToArray();
        var offers = Words.Skip(8).Select((word, index) => AddItem($"{word} gadget", index < 14 ? "Weapon part" : "Armor")).ToArray();

        // Prapor: 14 barters of one input (7 inputs x 2 counts), each giving a different offer.
        for (var index = 0; index < 14; index++)
        {
            Add(Prapor, [Part(_inputs[index % 7], index / 7 + 1)], Part(offers[index]));
        }

        // And 2-input barters, so that "2 kinds" has a pool.
        Add(Prapor, [Part(_inputs[0]), Part(_inputs[1], 2)], Part(offers[14]));
        Add(Prapor, [Part(_inputs[2]), Part(_inputs[3], 3)], Part(offers[15]));
        Add(Prapor, [Part(_inputs[4], 2), Part(_inputs[5])], Part(offers[16]));
        Add(Prapor, [Part(_inputs[6]), Part(_inputs[7], 2)], Part(offers[17]));
    }

    // ---- building blocks ------------------------------------------------------------------------------------------

    private QuizItem AddItem(string name, string type = "Barter item")
    {
        var item = new QuizItem(
            _items.Count + 1, name, null, type, true, new Dictionary<string, double>(), new Dictionary<string, string>());
        _items.Add(item);
        return item;
    }

    private static RecipeItem Part(QuizItem item, double count = 1, bool preset = false, int? minLevel = null, string? feedId = null) =>
        new(feedId ?? $"feed-{item.PageId}", item.PageId, count, preset, MinLevel: minLevel);

    private QuizBarter Add(string trader, RecipeItem[] inputs, RecipeItem offer, int level = 1, bool usable = true)
    {
        var barter = new QuizBarter($"b{_nextBarter++}", $"trader-{trader}", trader, level, inputs, offer, null, null)
        {
            Usable = usable
        };
        _barters.Add(barter);
        return barter;
    }

    private QuestionCatalog Catalog() => new(_items, []) { Barters = [.. _barters] };

    private static QuestionKind Kind(QuestionCatalog catalog, string trader, string name) =>
        new BarterSource().CreateGroups(catalog).Single(group => group.Name == trader).Kinds.Single(kind => kind.Name == $"{trader}: {name}");

    private static List<GeneratedQuizQuestion> Sweep(QuestionKind kind, int seeds = 6)
    {
        var questions = new List<GeneratedQuizQuestion>();
        for (var index = 0; index < kind.PoolSize; index++)
        {
            for (var seed = 0; seed < seeds; seed++)
            {
                if (kind.Ask(index, new Random(seed * 7919 + index)) is { } question)
                {
                    questions.Add(question);
                }
            }
        }

        return questions;
    }

    private List<GeneratedQuizQuestion> Gives(string trader = Prapor) => Sweep(Kind(Catalog(), trader, "barter-gives"));

    private List<GeneratedQuizQuestion> Costs(string trader = Prapor) => Sweep(Kind(Catalog(), trader, "barter-costs"));

    private static bool Shows(GeneratedQuizQuestion question, string itemName) =>
        question.Recipe!.Any(part => part.Label == itemName);

    private static string Text(GeneratedQuizQuestion question) =>
        string.Join(", ", question.Recipe!.Select(part => $"{part.Count}x {part.Label}"));

    // ---- the groups -----------------------------------------------------------------------------------------------

    [Fact]
    public void There_is_one_group_per_trader_with_two_kinds_and_nothing_without_barters()
    {
        Add(Skier, [Part(_inputs[0], 5)], Part(_items.Single(item => item.Name == "Mike gadget")));
        var groups = new BarterSource().CreateGroups(Catalog());
        Assert.Equal([Prapor, Skier], groups.Select(group => group.Name));
        Assert.All(groups, group =>
            Assert.Equal(["barter-gives", "barter-costs"], group.Kinds.Select(kind => kind.Name.Split(": ")[1])));
        Assert.Empty(new BarterSource().CreateGroups(new QuestionCatalog([], [])));
    }

    // ---- barter-gives ---------------------------------------------------------------------------------------------

    [Fact]
    public void Gives_shows_the_recipe_and_asks_for_the_only_item_it_gives()
    {
        var questions = Gives();
        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            Assert.Equal("What can you barter for these at Prapor?", question.Question);
            Assert.Equal(4, question.Answers.Count);
            Assert.Equal(4, question.Answers.Select(answer => answer.Label).Distinct().Count());
            // A recipe replaces the picture and the item name.
            Assert.Null(question.ItemName);
            Assert.Null(question.QuestionItemPageId);
            Assert.NotNull(question.Recipe);
            Assert.InRange(question.Recipe.Count, 1, QuizQuestionGenerator.MaxRecipeParts);
            Assert.All(question.Recipe, part => Assert.False(part.IsTool));

            var barter = _barters.Single(candidate => candidate.Trader == Prapor && candidate.Items.Count == question.Recipe.Count
                && candidate.Items.Select(item => (_items.Single(i => i.PageId == item.PageId).Name, (int)item.Count)).Order()
                    .SequenceEqual(question.Recipe.Select(part => (part.Label, part.Count)).Order()));
            var offer = _items.Single(item => item.PageId == barter.Offer.PageId);
            Assert.Equal(offer.Name, question.Answers[question.CorrectAnswerIndex].Label);
            Assert.Equal(offer.PageId, question.Answers[question.CorrectAnswerIndex].ItemPageId);
        }

        // Every barter of the trader that is not left out has its question.
        Assert.Equal(18, questions.Select(Text).Distinct().Count());
    }

    [Fact]
    public void Gives_wrong_answers_are_other_offers_of_the_trader_never_an_input_and_prefer_the_same_type()
    {
        var offeredByPrapor = _barters.Where(barter => barter.Trader == Prapor)
            .Select(barter => _items.Single(item => item.PageId == barter.Offer.PageId).Name)
            .ToHashSet();
        foreach (var question in Gives())
        {
            Assert.All(question.Answers, answer => Assert.Contains(answer.Label, offeredByPrapor));
            Assert.All(question.Recipe!, part => Assert.DoesNotContain(part.Label, question.Answers.Select(a => a.Label)));
            var correct = _items.Single(item => item.Name == question.Answers[question.CorrectAnswerIndex].Label);
            // 14 weapon parts and 4 armor pieces: a weapon part gets three weapon parts as the others.
            if (correct.Type == "Weapon part")
            {
                Assert.All(question.Answers, answer => Assert.Equal("Weapon part", _items.Single(item => item.Name == answer.Label).Type));
            }
        }
    }

    [Fact]
    public void Gives_never_offers_an_item_that_a_recipe_with_the_same_inputs_gives_elsewhere()
    {
        // Prapor: 1x Alpha crate gives India gadget. Lima gadget is another Prapor offer (for 1x Delta crate).
        bool Offers(string item) => Sweep(Kind(Catalog(), Prapor, "barter-gives"), 60)
            .Where(question => Text(question) == "1x Alpha crate")
            .Any(question => question.Answers.Any(answer => answer.Label == item));
        Assert.True(Offers("Lima gadget"), "without the rule, Lima gadget is a possible wrong answer");

        // Skier gives Lima gadget for the same inputs: now it is no wrong answer next to that recipe, whatever the trader.
        Add(Skier, [Part(_inputs[0])], Part(_items.Single(item => item.Name == "Lima gadget")));
        Assert.False(Offers("Lima gadget"));
        var question = Gives().First(candidate => Text(candidate) == "1x Alpha crate");
        Assert.Equal("India gadget", question.Answers[question.CorrectAnswerIndex].Label);
    }

    [Fact]
    public void Gives_skips_an_ambiguous_input_set_even_when_the_other_barter_is_not_used()
    {
        var x = AddItem("Yankee gadget", "Weapon part");
        var z = AddItem("Zulu gadget", "Weapon part");
        // The same inputs give two items at Prapor.
        Add(Prapor, [Part(_inputs[0], 3)], Part(x));
        Add(Prapor, [Part(_inputs[0], 3)], Part(z));
        Assert.DoesNotContain(Gives(), question => Text(question) == "3x Alpha crate");

        // ... and also when one of the two cannot be used by any question.
        var w = AddItem("Quartz gadget", "Weapon part");
        Add(Prapor, [Part(_inputs[1], 3)], Part(AddItem("Ypsilon gadget", "Weapon part")));
        Add(Prapor, [Part(_inputs[1], 3)], Part(w), usable: false);
        Assert.DoesNotContain(Gives(), question => Text(question) == "3x Bravo crate");
    }

    [Fact]
    public void Gives_skips_the_leak_and_colour_variants()
    {
        var inputZulu = AddItem("Zulu kit");
        var inputTan = AddItem("Cap (Tan)");
        Add(Prapor, [Part(inputZulu)], Part(AddItem("Zulu", "Weapon part")));           // the input's name contains the item's
        Add(Prapor, [Part(_inputs[2], 4)], Part(AddItem("Alpha crate mk2", "Weapon part"))); // no leak: asked
        Add(Prapor, [Part(AddItem("Delta crate mk3"))], Part(_items.Single(item => item.Name == "Delta crate"))); // the input contains the item
        Add(Prapor, [Part(inputTan)], Part(AddItem("Cap (Black)", "Weapon part")));     // colour variants

        var shown = Gives().Select(Text).ToHashSet();
        Assert.DoesNotContain("1x Zulu kit", shown);
        Assert.DoesNotContain("1x Delta crate mk3", shown);
        Assert.DoesNotContain("1x Cap (Tan)", shown);
        // Alpha crate mk2 is given for 4x Charlie crate: no leak there, so that one is asked.
        Assert.Contains("4x Charlie crate", shown);
    }

    [Fact]
    public void Gives_skips_items_that_cannot_be_asked_and_keeps_the_rest()
    {
        var unusable = AddItem("Unusable gadget", "Weapon part");
        var stack = AddItem("Stack gadget", "Weapon part");
        var repeated = AddItem("Repeat gadget", "Weapon part");
        var broken = AddItem("Fraction gadget", "Weapon part");
        var many = AddItem("Many gadget", "Weapon part");
        var limit = new[] { "q1", "q2", "q3", "q4", "q5", "q6", "q7", "q8" }.Select(name => AddItem($"{name} piece")).ToArray();
        var seven = limit.Take(7).Select(item => Part(item)).ToArray();

        Add(Prapor, [Part(AddItem("U1 piece"))], Part(unusable), usable: false);
        Add(Prapor, [Part(AddItem("S1 piece"))], Part(stack, 20));
        var r1 = AddItem("R1 piece");
        Add(Prapor, [Part(r1), Part(r1, 2, feedId: "other-feed-id")], Part(repeated)); // one page twice
        Add(Prapor, [Part(AddItem("F1 piece"), 2.5)], Part(broken));
        Add(Prapor, limit.Select(item => Part(item)).ToArray(), Part(many)); // 8 different inputs
        var sevenOffer = AddItem("Seven gadget", "Weapon part");
        Add(Prapor, seven, Part(sevenOffer));                                  // 7 is the most a recipe shows

        var recipes = Gives();
        Assert.DoesNotContain(recipes, question => Shows(question, "U1 piece"));
        Assert.DoesNotContain(recipes, question => Shows(question, "S1 piece"));
        Assert.DoesNotContain(recipes, question => Shows(question, "R1 piece"));
        Assert.DoesNotContain(recipes, question => Shows(question, "F1 piece"));
        Assert.DoesNotContain(recipes, question => Shows(question, "q8 piece"));
        var sevenQuestion = recipes.First(question => Shows(question, "q1 piece"));
        Assert.Equal(7, sevenQuestion.Recipe!.Count);
        Assert.Equal("Seven gadget", sevenQuestion.Answers[sevenQuestion.CorrectAnswerIndex].Label);
    }

    // ---- barter-costs ---------------------------------------------------------------------------------------------

    [Fact]
    public void Costs_asks_about_the_item_with_recipe_texts_and_the_real_one_is_the_only_right_answer()
    {
        var questions = Costs();
        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            Assert.Equal("What is the barter for this at Prapor?", question.Question);
            Assert.DoesNotContain("level", question.Question, StringComparison.OrdinalIgnoreCase);
            Assert.Null(question.Recipe);
            Assert.NotNull(question.ItemName);
            Assert.NotNull(question.QuestionItemPageId);
            Assert.Equal(4, question.Answers.Count);
            Assert.Equal(4, question.Answers.Select(answer => answer.Label).Distinct().Count());
            Assert.All(question.Answers, answer => Assert.True(answer.Label.Length <= BarterSource.MaxCostLabelLength));

            var offer = _items.Single(item => item.Name == question.ItemName);
            var real = _barters.Single(barter => barter.Offer.PageId == offer.PageId);
            Assert.Equal(Label(real), question.Answers[question.CorrectAnswerIndex].Label);
            // All four have as many kinds, so they all have a picture or none has.
            var kinds = real.Items.Count;
            Assert.All(question.Answers, answer => Assert.Equal(kinds, answer.Label.Split(" + ").Length));
            Assert.All(
                question.Answers,
                answer => Assert.Equal(kinds == 1, answer.ItemPageId is not null));
            if (kinds == 1)
            {
                Assert.Equal(real.Items[0].PageId, question.Answers[question.CorrectAnswerIndex].ItemPageId);
            }
        }
    }

    [Fact]
    public void Costs_has_a_changed_count_and_one_real_barter_of_another_item_with_its_own_twin_and_never_another_recipe_of_the_item()
    {
        var realLabelsOfOthers = new Dictionary<string, HashSet<string>>();
        foreach (var offer in _barters.GroupBy(barter => barter.Offer.PageId))
        {
            realLabelsOfOthers[_items.Single(item => item.PageId == offer.Key).Name] = offer.Select(Label).ToHashSet();
        }

        foreach (var question in Costs())
        {
            var mine = realLabelsOfOthers[question.ItemName!];
            var others = realLabelsOfOthers.Where(pair => pair.Key != question.ItemName).SelectMany(pair => pair.Value).ToHashSet();
            var wrong = question.Answers.Where((_, index) => index != question.CorrectAnswerIndex).Select(answer => answer.Label).ToArray();
            var correct = question.Answers[question.CorrectAnswerIndex].Label;
            Assert.DoesNotContain(wrong, mine.Contains);

            // One is a real barter of another item at the trader. The changed counts may also happen to be some.
            Assert.InRange(wrong.Count(others.Contains), 1, 3);

            // One has the same items as the right recipe with exactly one count different.
            var right = correct.Split(" + ");
            bool IsChange(string label)
            {
                var shown = label.Split(" + ");
                return shown.Length == right.Length
                    && right.Select(part => part.Split("x ", 2)[1]).SequenceEqual(shown.Select(part => part.Split("x ", 2)[1]))
                    && right.Zip(shown).Count(pair => pair.First != pair.Second) == 1;
            }

            Assert.Contains(wrong, IsChange);
            Assert.All(wrong, label => Assert.All(label.Split(" + "), part => Assert.True(int.Parse(part.Split("x ", 2)[0]) >= 1)));
        }
    }

    [Fact]
    public void Costs_skips_an_item_with_two_recipes_but_gives_still_asks_both()
    {
        var twice = AddItem("Twice gadget", "Weapon part");
        Add(Prapor, [Part(_inputs[0], 5)], Part(twice));
        Add(Prapor, [Part(_inputs[1], 5)], Part(twice));
        Assert.DoesNotContain(Costs(), question => question.ItemName == "Twice gadget");
        var gives = Gives();
        Assert.Contains(gives, question => Text(question) == "5x Alpha crate");
        Assert.Contains(gives, question => Text(question) == "5x Bravo crate");

        // The pool: the same recipe twice at two levels is one recipe, so it stays a costs subject.
        var once = AddItem("Once gadget", "Weapon part");
        Add(Prapor, [Part(_inputs[2], 5)], Part(once), level: 1);
        Add(Prapor, [Part(_inputs[2], 5)], Part(once), level: 3);
        Assert.Contains(Costs(), question => question.ItemName == "Once gadget");
    }

    [Fact]
    public void A_barter_twice_counts_once_also_at_another_loyalty_level()
    {
        var before = Kind(Catalog(), Prapor, "barter-gives").PoolSize;
        var extra = AddItem("Dup gadget", "Weapon part");
        Add(Prapor, [Part(_inputs[0], 7)], Part(extra), level: 1);
        Assert.Equal(before + 1, Kind(Catalog(), Prapor, "barter-gives").PoolSize);
        Add(Prapor, [Part(_inputs[0], 7)], Part(extra), level: 3);
        Add(Prapor, [Part(_inputs[0], 7)], Part(extra), level: 1);
        Assert.Equal(before + 1, Kind(Catalog(), Prapor, "barter-gives").PoolSize);
        Assert.Contains(Costs(), question => question.ItemName == "Dup gadget");
    }

    [Fact]
    public void Costs_leaves_out_recipes_that_are_too_long_or_have_many_kinds_but_gives_keeps_them()
    {
        var longA = AddItem("A very long item name that takes much room on a button");
        var longB = AddItem("Another very long item name that takes much room too");
        var item = AddItem("Wide gadget", "Weapon part");
        Add(Prapor, [Part(longA), Part(longB)], Part(item));
        var three = AddItem("Triple gadget", "Weapon part");
        Add(Prapor, [Part(_inputs[0], 6), Part(_inputs[1], 6), Part(_inputs[2], 6)], Part(three));

        Assert.DoesNotContain(Costs(), question => question.ItemName is "Wide gadget" or "Triple gadget");
        Assert.DoesNotContain(
            Costs(),
            question => question.Answers.Any(answer => answer.Label.Contains("very long") || answer.Label.Count(c => c == '+') > 1));
        var gives = Gives();
        Assert.Contains(gives, question => Shows(question, "A very long item name that takes much room on a button"));
        Assert.Contains(gives, question => Text(question) == "6x Alpha crate, 6x Bravo crate, 6x Charlie crate");
    }

    [Fact]
    public void Costs_skips_the_leak()
    {
        var gear = AddItem("Gear", "Weapon part");
        Add(Prapor, [Part(AddItem("Gear box"))], Part(gear));
        var cap = AddItem("Cap (Tan)", "Weapon part");
        Add(Prapor, [Part(AddItem("Cap (Black)"))], Part(cap));
        Assert.DoesNotContain(Costs(), question => question.ItemName is "Gear" or "Cap (Tan)");
        Assert.DoesNotContain(Gives(), question => Shows(question, "Gear box") || Shows(question, "Cap (Black)"));
    }

    // ---- changed counts that turn out real ------------------------------------------------------------------------

    [Fact]
    public void A_changed_count_that_is_a_real_recipe_is_refused()
    {
        var item = _inputs[0];
        var recipe = new List<(QuizItem Item, int Count)> { (item, 2) };
        string Key(int count) => BarterIndex.KeyOf([(item, count)]);
        var taken = new HashSet<string>();

        // 1, 3 and 4 are all real recipes of the item: nothing is left to change.
        HashSet<string> real = [Key(1), Key(3), Key(4)];
        for (var seed = 0; seed < 20; seed++)
        {
            Assert.Null(BarterSource.ChangeOneCount(recipe, real, taken, new Random(seed)));
        }

        // With 3 real, it can be 1 or 4, never 3 and never the same count.
        real = [Key(3)];
        var seen = new HashSet<int>();
        for (var seed = 0; seed < 60; seed++)
        {
            var changed = BarterSource.ChangeOneCount(recipe, real, taken, new Random(seed));
            Assert.NotNull(changed);
            seen.Add(changed[0].Count);
        }

        Assert.Equal([1, 4], seen.Order());

        // The text of another answer is refused as well.
        Assert.Null(BarterSource.ChangeOneCount(
            recipe,
            new HashSet<string>(),
            new HashSet<string> { "1x Alpha crate", "3x Alpha crate", "4x Alpha crate" },
            new Random(1)));
    }
    [Fact]
    public void Costs_has_two_pairs_of_answers_so_the_right_one_is_not_the_only_repeated_item()
    {
        var questions = Costs();
        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            var groups = question.Answers
                .Select((answer, index) => (Items: string.Join('+', answer.Label.Split(" + ").Select(part => part[(part.IndexOf("x ", StringComparison.Ordinal) + 2)..]).Order()), index))
                .GroupBy(entry => entry.Items)
                .ToList();
            // Two groups of two answers (same items, other counts), with no item in common.
            Assert.Equal(2, groups.Count);
            Assert.All(groups, group => Assert.Equal(2, group.Count()));
            Assert.Contains(groups, group => group.Any(entry => entry.index == question.CorrectAnswerIndex));
            Assert.Empty(groups[0].Key.Split('+').Intersect(groups[1].Key.Split('+')));
        }
    }


    [Fact]
    public void A_count_of_one_never_becomes_zero()
    {
        var recipe = new List<(QuizItem Item, int Count)> { (_inputs[0], 1) };
        for (var seed = 0; seed < 40; seed++)
        {
            var changed = BarterSource.ChangeOneCount(recipe, new HashSet<string>(), new HashSet<string>(), new Random(seed));
            Assert.NotNull(changed);
            Assert.True(changed[0].Count >= 2);
        }
    }

    // ---- dogtags and presets --------------------------------------------------------------------------------------

    [Fact]
    public void Dogtag_barters_are_never_asked_and_never_an_answer()
    {
        var tag = AddItem("Tagged dogtag");
        var reward = AddItem("Dogtag gadget", "Weapon part");
        Add(Prapor, [Part(tag, 2, minLevel: 20)], Part(reward));

        Assert.DoesNotContain(Gives(), question => Shows(question, "Tagged dogtag")
            || question.Answers.Any(answer => answer.Label == "Dogtag gadget"));
        Assert.DoesNotContain(
            Costs(),
            question => question.ItemName == "Dogtag gadget" || question.Answers.Any(answer => answer.Label.Contains("Tagged dogtag")));
    }

    [Fact]
    public void A_preset_is_asked_as_its_base_weapon_and_two_presets_of_one_base_are_skipped()
    {
        var single = AddItem("Mike rifle", "Weapon part");
        var twin = AddItem("Quebec rifle", "Weapon part");
        var inputSingle = AddItem("Single input");
        var inputTwinA = AddItem("Twin input A");
        var inputTwinB = AddItem("Twin input B");
        Add(Prapor, [Part(inputSingle)], Part(single, preset: true, feedId: "preset-mike-1"));
        Add(Prapor, [Part(inputTwinA)], Part(twin, preset: true, feedId: "preset-quebec-1"));
        Add(Prapor, [Part(inputTwinB)], Part(twin, preset: true, feedId: "preset-quebec-2"));

        var gives = Gives();
        var asked = gives.First(question => Shows(question, "Single input"));
        Assert.Equal("Mike rifle", asked.Answers[asked.CorrectAnswerIndex].Label);
        Assert.Equal(single.PageId, asked.Answers[asked.CorrectAnswerIndex].ItemPageId);
        Assert.DoesNotContain(gives, question => Shows(question, "Twin input A") || Shows(question, "Twin input B"));

        var costs = Costs();
        Assert.Contains(costs, question => question.ItemName == "Mike rifle");
        Assert.DoesNotContain(costs, question => question.ItemName == "Quebec rifle");
    }

    // ---- misc -----------------------------------------------------------------------------------------------------

    [Fact]
    public void Colour_variants_never_share_a_question()
    {
        Add(Prapor, [Part(_inputs[7], 4)], Part(AddItem("Hat (Tan)", "Weapon part")));
        Add(Prapor, [Part(_inputs[7], 5)], Part(AddItem("Hat (Black)", "Weapon part")));
        foreach (var question in Gives().Concat(Costs()))
        {
            var variants = question.Answers.Select(answer => ItemVariants.GetVariantKey(answer.Label)).ToArray();
            if (question.Recipe is not null)
            {
                Assert.Equal(variants.Length, variants.Distinct().Count());
            }
        }
    }

    [Fact]
    public void The_same_questions_come_out_for_the_same_numbers()
    {
        var first = Gives().Concat(Costs()).Select(Describe).ToArray();
        var second = Gives().Concat(Costs()).Select(Describe).ToArray();
        Assert.Equal(first, second);
    }

    private string Describe(GeneratedQuizQuestion question) =>
        $"{question.Question}|{question.ItemName}|{(question.Recipe is null ? "" : Text(question))}|"
        + string.Join(';', question.Answers.Select(answer => answer.Label)) + $"|{question.CorrectAnswerIndex}";

    private string Label(QuizBarter barter) =>
        string.Join(" + ", barter.Items.Select(item =>
            $"{(int)item.Count}x {_items.Single(candidate => candidate.PageId == item.PageId).Name}"));
}
