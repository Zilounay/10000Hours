using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TenThousandHours.Data;
using TenThousandHours.Questions;
using TenThousandHours.Questions.Sources;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>
/// A made-up game: seven traders with twelve quests each, which every test then adds its traps to. The kinds are
/// swept completely (every subject, several random seeds), so a rule that holds is checked on all of them.
/// </summary>
internal sealed class QuestWorld
{
    private static readonly string[] TraderNames = ["Prapor", "Therapist", "Skier", "Peacekeeper", "Mechanic", "Ragman", "Jaeger"];
    private static readonly string[] MapNames = ["Customs", "Woods", "Shoreline", "Reserve", "Interchange", "Factory"];
    private static readonly string[] Adjectives =
        ["Amber", "Brisk", "Cold", "Dusty", "Eager", "Faded", "Gentle", "Hollow", "Iron", "Jolly", "Keen", "Lucky"];
    private static readonly string[] Nouns =
        ["Falcon", "Harbor", "Lantern", "Meadow", "Orchard", "Pebble", "Quarry", "Ridge", "Summit", "Tunnel"];
    private static readonly string[] Targets =
        ["Scavs", "Raiders", "Rogues", "PMC operatives", "Cultists", "Sniper Scavs", "Bosses"];

    private readonly List<QuizItem> _items = [];
    private readonly List<QuizQuest> _quests = [];
    private int _nextTask;

    public QuestWorld(bool filler = true)
    {
        for (var index = 0; index < 150; index++)
        {
            Item($"Brass widget {index:000}");
        }

        for (var index = 0; index < 40; index++)
        {
            Item($"Painkiller tablet {index:000}", "Quest meds");
        }

        if (filler)
        {
            AddFiller();
        }
    }

    public IReadOnlyList<QuizItem> Items => _items;

    public IReadOnlyList<QuizQuest> Quests => _quests;

    public QuestionCatalog Catalog => new(_items, []) { Quests = _quests };

    public QuizItem Item(string name, string type = "Barter item", bool image = true)
    {
        var item = new QuizItem(
            _items.Count + 1, name, null, type, image,
            new Dictionary<string, double>(), new Dictionary<string, string> { ["type"] = type });
        _items.Add(item);
        return item;
    }

    public static QuizObjective Objective(
        string text, string type = "shoot", bool optional = false, params string[] maps) =>
        new(text, type, optional, maps);

    public QuizQuest Quest(
        string name,
        string trader,
        string? map = null,
        IEnumerable<QuizObjective>? objectives = null,
        IEnumerable<QuestRequirement>? requires = null,
        IEnumerable<QuizItem>? rewards = null,
        IEnumerable<QuizItem>? related = null,
        string? faction = null)
    {
        var rewardIds = (rewards ?? []).Select(item => item.PageId).ToArray();
        var quest = new QuizQuest(
            $"task{_nextTask++:0000}",
            name,
            trader,
            faction,
            map,
            (objectives ?? []).ToArray(),
            (requires ?? []).ToArray(),
            rewardIds,
            rewardIds.Concat((related ?? []).Select(item => item.PageId)).Distinct().ToArray());
        _quests.Add(quest);
        return quest;
    }

    public static QuestRequirement After(QuizQuest quest, params string[] statuses) =>
        new(quest.TaskId, statuses.Length == 0 ? ["complete"] : statuses);

    private void AddFiller()
    {
        var index = 0;
        foreach (var trader in TraderNames)
        {
            for (var number = 0; number < 12; number++, index++)
            {
                var map = MapNames[index % MapNames.Length];
                var objectives = new[]
                {
                    Objective($"Eliminate {Targets[index % Targets.Length]} {index / 7 + 3} times on {map}", "shoot", false, map),
                    Objective($"Stash the {Nouns[(index + 3) % Nouns.Length].ToLowerInvariant()} spare part number {index} on {map}", "plantItem", false, map)
                };
                Quest(
                    $"{Adjectives[number]} {Nouns[(index / 12 + number) % Nouns.Length]} {index}",
                    trader,
                    map,
                    objectives,
                    rewards: [_items[index]]);
            }
        }
    }

    /// <summary>Stores the world in a test database: items with pictures, and the quests as the sync would.</summary>
    public void AddTo(TestCatalog catalog)
    {
        var ids = new Dictionary<long, long>();
        foreach (var item in _items)
        {
            var row = catalog.Add(item.Type, item.Name);
            row.ImageStorageKey = $"images/{row.PageId}.png";
            ids[item.PageId] = row.PageId;
        }

        foreach (var quest in _quests)
        {
            catalog.AddFeedQuest(new FeedQuest
            {
                TaskId = quest.TaskId,
                Name = quest.Name,
                TraderName = quest.Trader,
                FactionName = quest.Faction,
                MapName = quest.Map,
                ObjectivesJson = JsonSerializer.Serialize(quest.Objectives),
                RequirementsJson = JsonSerializer.Serialize(quest.Requirements),
                RewardItemPageIdsJson = JsonSerializer.Serialize(quest.RewardItems.Select(id => ids[id])),
                RelatedItemPageIdsJson = JsonSerializer.Serialize(quest.RelatedItems.Select(id => ids[id]))
            });
        }
    }

    public QuestionKind Kind(string name) =>
        new QuestSource().CreateGroups(Catalog).Single().Kinds.Single(kind => kind.Name == name);

    /// <summary>Every subject of the kind, asked with several seeds. A subject that gives no question is skipped.</summary>
    public IReadOnlyList<GeneratedQuizQuestion> AskAll(string kindName, int seeds = 4)
    {
        var kind = Kind(kindName);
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

    public static string Correct(GeneratedQuizQuestion question) => question.Answers[question.CorrectAnswerIndex].Label;

    public static string Wrapped(string question) =>
        question[(question.IndexOf('"') + 1)..question.LastIndexOf('"')];
}

public sealed class QuestQuestionTests
{
    private static readonly string[] AllKinds =
        ["trader", "objective-to-quest", "quest-to-objective", "map", "unlock", "reward"];

    // ---- Every kind ----

    [Fact]
    public void Every_kind_has_a_pool_and_asks_four_different_answers_with_one_right()
    {
        var world = new QuestWorld();
        var parent = world.Quest("Opening Move", "Prapor", "Customs",
            [QuestWorld.Objective("Locate the old gate on Customs", "visit", false, "Customs")]);
        world.Quest("Second Step", "Prapor", "Customs",
            [QuestWorld.Objective("Locate the broken fence on Customs", "visit", false, "Customs")],
            [QuestWorld.After(parent)]);

        foreach (var kind in AllKinds)
        {
            var questions = world.AskAll(kind);
            Assert.True(questions.Count > (kind == "unlock" ? 2 : 20), $"{kind} asked only {questions.Count} questions");
            foreach (var question in questions)
            {
                Assert.Equal(4, question.Answers.Count);
                Assert.Equal(4, question.Answers.Select(answer => answer.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count());
                Assert.InRange(question.CorrectAnswerIndex, 0, 3);
                Assert.Null(question.ItemName);
                Assert.Null(question.QuestionItemPageId);
                Assert.Contains('"', question.Question);
            }
        }
    }

    [Fact]
    public void The_same_round_gives_the_same_question()
    {
        var world = new QuestWorld();
        var kind = world.Kind("objective-to-quest");
        var first = kind.Ask(3, new Random(5))!;
        var second = world.Kind("objective-to-quest").Ask(3, new Random(5))!;
        Assert.Equal(first.Question, second.Question);
        Assert.Equal(first.Answers.Select(answer => answer.Label), second.Answers.Select(answer => answer.Label));
    }

    // ---- Ref, the wiki and the other things that are not Tarkov quests ----

    [Fact]
    public void Ref_and_pvp_zone_quests_are_never_asked_or_offered()
    {
        var world = new QuestWorld();
        world.Quest("Arena Bout", "Ref", "Customs",
            [QuestWorld.Objective("Win three fights in the arena today", "shoot")], rewards: [world.Items[100]]);
        world.Quest("Zone Fight [PVP ZONE]", "Fence", "Customs",
            [QuestWorld.Objective("Eliminate twelve players in the zone", "shoot")]);

        foreach (var kind in AllKinds)
        {
            foreach (var question in world.AskAll(kind))
            {
                var everything = question.Question + "|" + string.Join('|', question.Answers.Select(answer => answer.Label));
                Assert.DoesNotContain("Arena Bout", everything);
                Assert.DoesNotContain("arena", everything);
                Assert.DoesNotContain("Zone Fight", everything);
                Assert.DoesNotContain("PVP ZONE", everything);
                Assert.DoesNotContain("twelve players", everything);
                Assert.DoesNotContain("Ref", question.Answers.Select(answer => answer.Label));
            }
        }
    }

    [Fact]
    public async Task A_quest_that_is_only_on_the_wiki_is_never_asked()
    {
        await using var catalog = new TestCatalog();
        var item = catalog.Add("Barter item", "Gold chain");
        item.ImageStorageKey = "images/1.png";
        catalog.AddWikiQuest("Old Event Quest");
        catalog.AddFeedQuest(new FeedQuest
        {
            TaskId = "feed1", Name = "Current Quest", TraderName = "Prapor",
            ObjectivesJson = "[]", RequirementsJson = "[]", RewardItemPageIdsJson = "[]", RelatedItemPageIdsJson = "[]"
        });
        await catalog.SaveAsync(TestContext.Current.CancellationToken);

        var loaded = await QuestionCatalog.LoadAsync(catalog);

        Assert.Equal(["Current Quest"], loaded.Quests.Select(quest => quest.Name));
    }

    [Fact]
    public async Task The_generator_asks_quest_questions_from_the_stored_quests()
    {
        await using var catalog = new TestCatalog();
        new QuestWorld().AddTo(catalog);
        await catalog.SaveAsync(TestContext.Current.CancellationToken);
        var generator = TestCatalog.CreateGenerator(catalog, new Dictionary<string, int> { ["quests"] = 1 });

        var questions = new List<GeneratedQuizQuestion>();
        for (var round = 0; round < 60; round++)
        {
            questions.Add((await generator.GenerateAsync(RoundExporter.GameSlug, 89_000_000 + round, TestContext.Current.CancellationToken))!);
        }

        Assert.All(questions, question => Assert.Equal("quests", question.Category));
        Assert.True(questions.Select(question => question.Question).Distinct().Count() > 40);
    }

    // ---- Which trader gives the quest "X"? ----

    [Fact]
    public void The_right_trader_is_the_quests_and_the_wrong_ones_are_other_traders()
    {
        var world = new QuestWorld();
        var givers = world.Quests.ToDictionary(quest => quest.Name, quest => quest.Trader);
        var questions = world.AskAll("trader");
        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            Assert.Equal(givers[QuestWorld.Wrapped(question.Question)], QuestWorld.Correct(question));
        }
    }

    [Fact]
    public void A_quest_two_traders_give_is_not_asked_who_gives_it()
    {
        var world = new QuestWorld();
        world.Quest("Shared Burden", "Prapor");
        world.Quest("Shared Burden", "Skier");

        Assert.DoesNotContain(world.AskAll("trader"), question => question.Question.Contains("Shared Burden"));
    }

    [Theory]
    [InlineData("Ragman's Debt")]
    [InlineData("the road to jaeger")]
    [InlineData("PEACEKEEPER Protocol")]
    [InlineData("Lightkeeper's Word")]
    public void A_quest_whose_name_shows_a_trader_is_not_asked_who_gives_it(string name)
    {
        var world = new QuestWorld();
        world.Quest("Lightkeeper's Word", "Lightkeeper");
        world.Quest(name, "Mechanic");

        Assert.DoesNotContain(world.AskAll("trader"), question => question.Question.Contains(name));
    }

    [Theory]
    [InlineData("Jaegerstein Plan")]
    [InlineData("Invasive Therapy")]
    [InlineData("Mechanical Heart")]
    [InlineData("Peacekeeping Duty")]
    public void A_word_that_starts_like_a_trader_is_a_leak_too(string name)
    {
        var world = new QuestWorld();
        world.Quest(name, "Therapist");

        Assert.DoesNotContain(world.AskAll("trader"), question => question.Question.Contains(name));
    }

    [Fact]
    public void A_name_that_has_nothing_to_do_with_a_trader_is_asked()
    {
        var world = new QuestWorld();
        world.Quest("Sleepy Hollow", "Mechanic");

        Assert.Contains(world.AskAll("trader"), question => question.Question.Contains("Sleepy Hollow"));
    }

    // ---- Which quest has the objective "..."? ----

    [Fact]
    public void An_objective_belongs_to_the_quest_that_is_the_right_answer_and_to_no_other()
    {
        var world = new QuestWorld();
        world.Quest("Twin Task A", "Prapor", null, [QuestWorld.Objective("Locate the shared signal tower in the woods", "visit")]);
        world.Quest("Twin Task B", "Prapor", null, [QuestWorld.Objective("Locate the shared signal tower in the woods", "visit")]);
        var owners = world.Quests
            .SelectMany(quest => quest.Objectives.Select(objective => (objective.Text, quest.Name)))
            .ToLookup(pair => pair.Text, pair => pair.Name);

        var questions = world.AskAll("objective-to-quest");

        Assert.NotEmpty(questions);
        Assert.DoesNotContain(questions, question => question.Question.Contains("shared signal tower"));
        foreach (var question in questions)
        {
            var text = QuestWorld.Wrapped(question.Question);
            Assert.Equal([QuestWorld.Correct(question)], owners[text].Distinct());
            foreach (var answer in question.Answers.Where((_, index) => index != question.CorrectAnswerIndex))
            {
                Assert.DoesNotContain(text, world.Quests.Where(quest => quest.Name == answer.Label)
                    .SelectMany(quest => quest.Objectives).Select(objective => objective.Text));
            }
        }
    }

    [Fact]
    public void The_two_versions_of_a_quest_are_one_quest_and_their_shared_objective_is_asked()
    {
        var world = new QuestWorld();
        var shared = QuestWorld.Objective("Deliver the secret parcel to the old lighthouse keeper", "visit");
        world.Quest("Parcel Post", "Ragman", null, [shared], faction: "BEAR");
        world.Quest("Parcel Post", "Ragman", null, [shared], faction: "USEC");

        var questions = world.AskAll("objective-to-quest").Where(question => question.Question.Contains("secret parcel")).ToArray();

        Assert.NotEmpty(questions);
        Assert.All(questions, question =>
        {
            Assert.Equal("Parcel Post", QuestWorld.Correct(question));
            Assert.Single(question.Answers, answer => answer.Label == "Parcel Post");
        });
    }

    [Theory]
    [InlineData("giveItem", "Hand over the items")]
    [InlineData("giveItem", "Hand over the found in raid medicine items")]
    [InlineData("giveQuestItem", "Hand over the Hard Drive to the trader")]
    [InlineData("taskStatus", "Complete the task Opening Move today")]
    [InlineData("traderLevel", "Reach Loyalty Level 3 with Prapor")]
    [InlineData("shoot", "Kill them all, quickly and with a lot of care, however you manage to do it, in every raid you play today")]
    public void Vague_optional_and_too_long_objectives_are_never_asked(string type, string text)
    {
        var world = new QuestWorld();
        world.Quest("Vague One", "Prapor", null, [QuestWorld.Objective(text, type)]);
        world.Quest("Optional One", "Prapor", null, [QuestWorld.Objective("Eliminate ten Scavs while wearing a bucket", "shoot", true)]);

        var questions = world.AskAll("objective-to-quest").Concat(world.AskAll("quest-to-objective"));

        Assert.DoesNotContain(questions, question => question.Question.Contains(text) || question.Answers.Any(answer => answer.Label == text));
        Assert.DoesNotContain(questions, question => question.Question.Contains("wearing a bucket")
            || question.Answers.Any(answer => answer.Label.Contains("wearing a bucket")));
    }

    [Fact]
    public void A_hand_over_that_names_the_item_is_asked()
    {
        var world = new QuestWorld();
        world.Quest("Fancy Swap", "Prapor", null, [QuestWorld.Objective("Hand over the found in raid Antique axe", "giveItem")]);

        Assert.Contains(world.AskAll("objective-to-quest"), question => question.Question.Contains("Antique axe"));
    }

    [Fact]
    public void A_quest_name_in_the_objective_or_in_a_wrong_answer_is_a_leak_and_is_left_out()
    {
        var world = new QuestWorld();
        world.Quest("Silver Lake", "Prapor");
        world.Quest("Leaky Task", "Prapor", null, [QuestWorld.Objective("Search the shore of the silver lake for traces", "visit")]);
        world.Quest("Honest Task", "Prapor", null, [QuestWorld.Objective("Search the ridge above the old quarry for traces", "visit")]);

        var questions = world.AskAll("objective-to-quest");

        foreach (var question in questions)
        {
            var text = QuestWorld.Wrapped(question.Question);
            Assert.DoesNotContain(question.Answers, answer => QuestText.Mentions(text, answer.Label));
        }

        Assert.Contains(questions, question => question.Question.Contains("old quarry"));
    }

    [Fact]
    public void The_four_quests_are_of_four_different_series_and_the_trader_is_kept_when_possible()
    {
        var world = new QuestWorld();
        for (var part = 1; part <= 8; part++)
        {
            world.Quest($"Gunsmith - Part {part}", "Mechanic", null,
                [QuestWorld.Objective($"Modify the rifle number {part} to the given specification", "buildWeapon")]);
        }

        var questions = world.AskAll("objective-to-quest");

        Assert.Contains(questions, question => question.Question.Contains("rifle number"));
        foreach (var question in questions)
        {
            var series = question.Answers.Select(answer => QuestText.SeriesKey(answer.Label)).ToArray();
            Assert.All(series, one => Assert.Single(series, other => QuestText.SameSeries(one, other)));
        }

        // Mechanic has 12 filler quests besides: the wrong answers come from his own quests.
        var traders = world.Quests.GroupBy(quest => quest.Name).ToDictionary(group => group.Key, group => group.First().Trader);
        foreach (var question in questions.Where(question => question.Question.Contains("rifle number")))
        {
            Assert.All(question.Answers, answer => Assert.Equal("Mechanic", traders[answer.Label]));
        }
    }

    // ---- What do you have to do in "X"? ----

    [Fact]
    public void A_wrong_objective_is_never_one_of_the_quests_own_even_an_optional_one()
    {
        var world = new QuestWorld();
        var quest = world.Quest("Many Tasks", "Skier", "Woods",
        [
            QuestWorld.Objective("Eliminate Scavs on Woods", "shoot", false, "Woods"),
            QuestWorld.Objective("Eliminate Scavs on Woods with a pistol", "shoot", true, "Woods")
        ]);
        world.Quest("Other Task", "Skier", "Woods", [QuestWorld.Objective("Eliminate Rogues on Woods", "shoot", false, "Woods")]);
        world.Quest("Third Task", "Skier", "Woods", [QuestWorld.Objective("Eliminate Raiders on Woods", "shoot", false, "Woods")]);
        world.Quest("Fourth Task", "Skier", "Woods", [QuestWorld.Objective("Eliminate Cultists on Woods", "shoot", false, "Woods")]);

        var questions = world.AskAll("quest-to-objective").Where(question => question.Question.Contains("Many Tasks")).ToArray();

        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            Assert.Equal("Eliminate Scavs on Woods", QuestWorld.Correct(question));
            foreach (var wrong in question.Answers.Where((_, index) => index != question.CorrectAnswerIndex))
            {
                Assert.DoesNotContain(quest.Objectives, own => QuestText.Overlap(own.Text, wrong.Label));
            }
        }
    }

    [Fact]
    public void The_answers_are_of_one_form_and_about_one_length()
    {
        var world = new QuestWorld();
        world.Quest("Long Winded", "Jaeger", null,
            [QuestWorld.Objective("Eliminate Scavs wearing a Kolpak-1S riot helmet on Customs with the AK-104", "shoot", false, "Customs")]);
        world.Quest("Short Stuff", "Jaeger", null, [QuestWorld.Objective("Stash a ration", "plantItem")]);
        var types = world.Quests.SelectMany(quest => quest.Objectives).ToDictionary(objective => objective.Text, objective => objective.Type);

        var questions = world.AskAll("quest-to-objective");

        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            var lengths = question.Answers.Select(answer => answer.Label.Length).ToArray();
            Assert.True(lengths.Max() <= QuestSource.MaxObjectiveLength);
            var correct = QuestWorld.Correct(question);
            Assert.All(question.Answers, answer =>
            {
                Assert.Equal(types[correct], types[answer.Label]);
                Assert.True(Math.Abs(answer.Label.Length - correct.Length) <= Math.Max(15, correct.Length * 0.35));
            });
        }
    }

    [Fact]
    public void The_quest_name_in_an_objective_is_a_leak()
    {
        var world = new QuestWorld();
        world.Quest("Lone Wolf", "Therapist", null,
            [QuestWorld.Objective("Find the lone wolf den and hold it for a minute", "visit")]);

        Assert.DoesNotContain(world.AskAll("quest-to-objective"), question => question.Question.Contains("Lone Wolf"));
    }

    [Fact]
    public void Parts_of_one_series_never_meet_in_the_answers()
    {
        var world = new QuestWorld();
        for (var part = 1; part <= 6; part++)
        {
            world.Quest($"Test Drive - Part {part}", "Jaeger", null,
                [QuestWorld.Objective($"Drive the prototype car number {part} around the track", "visit")]);
        }

        foreach (var question in world.AskAll("quest-to-objective").Where(question => question.Question.Contains("Test Drive")))
        {
            Assert.DoesNotContain(question.Answers, answer => answer.Label.Contains("prototype car number")
                && answer.Label != QuestWorld.Correct(question));
        }
    }

    // ---- On which map is the quest "X"? ----

    [Fact]
    public void A_quest_on_two_maps_is_not_asked_and_the_right_map_is_the_only_one()
    {
        var world = new QuestWorld();
        world.Quest("Border Crossing", "Prapor", "Woods",
            [QuestWorld.Objective("Use the transit to the next area", "visit", false, "Woods", "Reserve")]);
        world.Quest("Optional Detour", "Prapor", "Woods",
        [
            QuestWorld.Objective("Search the old shack for supplies", "visit", false, "Woods"),
            QuestWorld.Objective("Search the harbor office for supplies", "visit", true, "Shoreline")
        ]);

        var questions = world.AskAll("map");

        Assert.DoesNotContain(questions, question => question.Question.Contains("Border Crossing"));
        Assert.DoesNotContain(questions, question => question.Question.Contains("Optional Detour"));
        var quests = world.Quests.GroupBy(quest => quest.Name).ToDictionary(group => group.Key, group => group.First());
        foreach (var question in questions)
        {
            Assert.Equal(quests[QuestWorld.Wrapped(question.Question)].Map, QuestWorld.Correct(question));
        }
    }

    [Fact]
    public void The_variants_of_a_map_are_one_map()
    {
        var world = new QuestWorld();
        world.Quest("Zero Hour", "Mechanic", "Ground Zero",
            [QuestWorld.Objective("Search the first aid station for traces", "visit", false, "Ground Zero 21+", "Ground Zero")]);
        for (var index = 0; index < 4; index++)
        {
            world.Quest($"Zero Filler {index} Alpha", "Mechanic", "Ground Zero 21+",
                [QuestWorld.Objective($"Search the supply depot number {index} for traces", "visit", false, "Ground Zero 21+")]);
        }

        var questions = world.AskAll("map");

        var zero = questions.Where(question => question.Question.Contains("Zero Hour")).ToArray();
        Assert.NotEmpty(zero);
        foreach (var question in questions)
        {
            Assert.DoesNotContain(question.Answers, answer => answer.Label == "Ground Zero 21+");
            Assert.DoesNotContain(question.Answers, answer => answer.Label == "Night Factory");
        }

        Assert.All(zero, question => Assert.Equal("Ground Zero", QuestWorld.Correct(question)));
    }

    [Fact]
    public void A_map_in_the_name_or_another_map_in_an_objective_is_a_leak()
    {
        var world = new QuestWorld();
        world.Quest("Customs Duty", "Prapor", "Customs", [QuestWorld.Objective("Search the dorm for traces", "visit", false, "Customs")]);
        world.Quest("Quiet Exit", "Prapor", "Customs",
            [QuestWorld.Objective("Leave Customs and go through the border to Woods", "extract", false, "Customs")]);

        var questions = world.AskAll("map");

        Assert.DoesNotContain(questions, question => question.Question.Contains("Customs Duty"));
        Assert.DoesNotContain(questions, question => question.Question.Contains("Quiet Exit"));
    }

    // ---- Which quest do you unlock by finishing "X"? ----

    [Fact]
    public void The_right_quest_needs_only_the_quest_in_the_question()
    {
        var world = new QuestWorld();
        var root = world.Quest("Root Quest", "Prapor");
        world.Quest("Only Child", "Prapor", requires: [QuestWorld.After(root)]);
        var other = world.Quest("Other Parent", "Prapor");
        world.Quest("Needs Both", "Prapor", requires: [QuestWorld.After(root), QuestWorld.After(other)]);
        world.Quest("Needs Start", "Prapor", requires: [QuestWorld.After(root, "active")]);

        var questions = world.AskAll("unlock").Where(question => question.Question.Contains("Root Quest")).ToArray();

        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            Assert.Equal("Only Child", QuestWorld.Correct(question));
            // Anything that needs the quest in any way is not a wrong answer.
            Assert.DoesNotContain(question.Answers, answer => answer.Label is "Needs Both" or "Needs Start");
        }

        Assert.DoesNotContain(
            world.AskAll("unlock").Where(question => question.Question.Contains("Other Parent")),
            question => question.Answers.Any(answer => answer.Label == "Needs Both"));
    }

    [Fact]
    public void Grandchildren_and_siblings_are_not_wrong_answers()
    {
        var world = new QuestWorld();
        var root = world.Quest("Root Quest", "Skier");
        var child = world.Quest("First Child", "Skier", requires: [QuestWorld.After(root)]);
        world.Quest("Second Child", "Skier", requires: [QuestWorld.After(root)]);
        world.Quest("Grandchild", "Skier", requires: [QuestWorld.After(child)]);
        world.Quest("Great Grandchild", "Skier", requires: [QuestWorld.After(child)]);

        var questions = world.AskAll("unlock").Where(question => question.Question.Contains("Root Quest")).ToArray();

        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            var wrong = question.Answers.Where((_, index) => index != question.CorrectAnswerIndex).Select(answer => answer.Label);
            Assert.DoesNotContain(wrong, label => label is "First Child" or "Second Child" or "Grandchild" or "Great Grandchild");
        }
    }

    [Fact]
    public void A_series_never_meets_itself_in_the_question_or_the_answers()
    {
        var world = new QuestWorld();
        var previous = world.Quest("Gunsmith - Part 1", "Mechanic");
        for (var part = 2; part <= 8; part++)
        {
            previous = world.Quest($"Gunsmith - Part {part}", "Mechanic", requires: [QuestWorld.After(previous)]);
        }

        var chain = world.Quest("Quiet Beginning", "Mechanic");
        world.Quest("Gunsmith Intro - Part 1", "Mechanic", requires: [QuestWorld.After(chain)]);
        var questions = world.AskAll("unlock");

        Assert.DoesNotContain(questions, question => question.Question.Contains("Gunsmith - Part")
            && question.Answers.Any(answer => answer.Label.StartsWith("Gunsmith - Part", StringComparison.Ordinal)));
        foreach (var question in questions)
        {
            var series = question.Answers.Select(answer => QuestText.SeriesKey(answer.Label)).ToArray();
            Assert.All(series, one => Assert.Single(series, other => QuestText.SameSeries(one, other)));
            Assert.DoesNotContain(series, other => QuestText.SameSeries(QuestText.SeriesKey(QuestWorld.Wrapped(question.Question)), other));
        }
    }

    [Fact]
    public void Both_versions_of_a_child_count_when_each_needs_only_the_parent()
    {
        var world = new QuestWorld();
        var root = world.Quest("Twin Root", "Ragman");
        world.Quest("Fitting - Bear", "Ragman", requires: [QuestWorld.After(root)], faction: "BEAR");
        world.Quest("Fitting - Bear", "Ragman", requires: [QuestWorld.After(root)], faction: "USEC");

        var questions = world.AskAll("unlock").Where(question => question.Question.Contains("Twin Root")).ToArray();

        Assert.NotEmpty(questions);
        Assert.All(questions, question => Assert.Equal("Fitting - Bear", QuestWorld.Correct(question)));
    }

    [Fact]
    public void Series_that_share_their_first_words_count_as_one()
    {
        Assert.True(QuestText.SameSeries("gunsmith", "gunsmith master"));
        Assert.True(QuestText.SameSeries("gunsmith master", "gunsmith"));
        Assert.True(QuestText.SameSeries("hot wheels", "hot wheels"));
        Assert.False(QuestText.SameSeries("gun", "gunsmith"));
        Assert.False(QuestText.SameSeries("debut", "checking"));
    }

    // ---- Which of these is a reward for the quest "X"? ----

    [Fact]
    public void A_wrong_reward_is_no_reward_of_the_quest_in_any_form()
    {
        var world = new QuestWorld();
        var carbine = world.Item("Compact carbine", "Weapon");
        var carbinePreset = world.Item("Compact carbine parts kit", "Weapon");
        var rounds = world.Item("Heavy rounds", "Weapon");
        var starter = world.Item("Starter pack", "Weapon");
        var unlocked = world.Item("Unlocked scope", "Weapon");
        var gift = world.Item("Plain gift", "Weapon");
        for (var index = 0; index < 8; index++)
        {
            world.Item($"Spare weapon {index}", "Weapon");
        }

        world.Quest("Arms Dealer", "Prapor", rewards: [gift], related: [carbine, carbinePreset, rounds, starter, unlocked]);
        var forbidden = new[] { gift, carbine, carbinePreset, rounds, starter, unlocked }.Select(item => item.Name).ToHashSet();

        var questions = world.AskAll("reward").Where(question => question.Question.Contains("Arms Dealer")).ToArray();

        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            Assert.Equal("Plain gift", QuestWorld.Correct(question));
            Assert.DoesNotContain(
                question.Answers.Where((_, index) => index != question.CorrectAnswerIndex),
                answer => forbidden.Contains(answer.Label));
        }
    }

    [Fact]
    public void A_colour_variant_of_a_reward_is_not_a_wrong_answer_and_a_variant_pair_is_not_offered_twice()
    {
        var world = new QuestWorld();
        var reward = world.Item("Cargo backpack (Black)", "Backpack");
        world.Item("Cargo backpack (Coyote)", "Backpack");
        world.Item("Scout backpack (Green)", "Backpack");
        world.Item("Scout backpack (Tan)", "Backpack");
        world.Item("Hiker backpack", "Backpack");
        world.Item("Roll backpack", "Backpack");
        world.Item("Tube backpack", "Backpack");
        world.Quest("Pack Mule", "Therapist", rewards: [reward]);

        var questions = world.AskAll("reward").Where(question => question.Question.Contains("Pack Mule")).ToArray();

        Assert.NotEmpty(questions);
        foreach (var question in questions)
        {
            Assert.DoesNotContain(question.Answers, answer => answer.Label == "Cargo backpack (Coyote)");
            var keys = question.Answers.Select(answer => ItemVariants.GetVariantKey(answer.Label)).ToArray();
            Assert.Equal(keys.Length, keys.Distinct().Count());
        }
    }

    [Fact]
    public void Rewards_are_items_with_pictures_of_one_type_and_a_name_that_is_not_in_the_quest_name()
    {
        var world = new QuestWorld();
        var pictureless = world.Item("Mystery crate", "Barter item", image: false);
        var leaky = world.Item("Beanie", "Barter item");
        var fine = world.Item("Golden egg", "Barter item");
        world.Quest("Beanie Business", "Ragman", rewards: [leaky, pictureless]);
        world.Quest("Egg Hunt", "Ragman", rewards: [fine, pictureless]);

        var questions = world.AskAll("reward");

        Assert.DoesNotContain(questions, question => question.Question.Contains("Beanie Business"));
        Assert.DoesNotContain(questions, question => question.Answers.Any(answer => answer.Label == "Mystery crate"));
        Assert.Contains(questions, question => question.Question.Contains("Egg Hunt") && QuestWorld.Correct(question) == "Golden egg");
        var types = world.Items.ToDictionary(item => item.Name, item => item.Type);
        foreach (var question in questions)
        {
            Assert.All(question.Answers, answer => Assert.NotNull(answer.ItemPageId));
            Assert.Single(question.Answers.Select(answer => types[answer.Label]).Distinct());
        }
    }

    [Fact]
    public void A_reward_only_one_version_of_a_quest_gives_is_not_asked()
    {
        var world = new QuestWorld();
        var both = world.Item("Shared prize", "Meds");
        var onlyBear = world.Item("Bear prize", "Meds");
        for (var index = 0; index < 6; index++)
        {
            world.Item($"Spare prize {index}", "Meds");
        }

        world.Quest("Two Faces", "Jaeger", rewards: [both, onlyBear], faction: "BEAR");
        world.Quest("Two Faces", "Jaeger", rewards: [both], faction: "USEC");

        var questions = world.AskAll("reward").Where(question => question.Question.Contains("Two Faces")).ToArray();

        Assert.NotEmpty(questions);
        Assert.All(questions, question => Assert.Equal("Shared prize", QuestWorld.Correct(question)));
        // What either version gives is never a wrong answer.
        Assert.DoesNotContain(questions, question => question.Answers.Any(answer => answer.Label == "Bear prize"));
    }

    // ---- Sync: the feed as stored rows ----

    private const string TasksJson = """
    {"data":{"tasks":{
      "q1":{"id":"q1","name":"q1 name","trader":"tr1","factionName":"Any","map":"m1",
        "taskRequirements":[{"task":"q0","status":["complete"]}],
        "objectives":[
          {"id":"o1","description":"o1","type":"shoot","optional":false,"maps":["m1","unknown"]},
          {"id":"o2","description":"o2","type":"visit","optional":true,"maps":[]},
          {"id":"o3","description":"o3","type":"visit","optional":false,"maps":[]}],
        "startRewards":{"items":[{"item":"i-start","count":1}],"offerUnlock":[]},
        "finishRewards":{"items":[
            {"item":"i-money","count":5000},
            {"item":"i-gun-preset","count":1},
            {"item":"i-ammo-box","count":1},
            {"item":"i-plain","count":2}],
          "offerUnlock":[{"id":"x","level":2,"item":"i-offer","count":1,"contains":[{"item":"i-offer-part","count":1}]}]},
        "failureOutcome":{"items":[{"item":"i-fail","count":1}],"offerUnlock":[]}},
      "q2":{"id":"q2","name":"q2 name","trader":"tr1","objectives":[],"startRewards":{"items":[]},"finishRewards":{"items":[]}},
      "q3":{"id":"q3","name":"q3 name","trader":"unknown-trader","objectives":[]}
    }}}
    """;

    private const string TextsJson = """
    {"data":{"q1 name":"Sample Quest","q2 name":"","o1":"Eliminate Scavs on Customs","o2":"An optional thing","q3 name":"Lost Quest"}}
    """;

    private static (JsonDocument Tasks, JsonDocument Texts, TarkovFeedItems Feed, FeedItemMatcher Matcher) Parse(
        out JsonDocument itemsDocument)
    {
        itemsDocument = JsonDocument.Parse("""
        {"data":{"items":{
          "i-money":{"id":"i-money","categories":["543be5dd4bdc2deb348b4569"],"types":["noFlea"],"wikiLink":"https://x/wiki/Roubles"},
          "i-gun":{"id":"i-gun","types":["gun"],"wikiLink":"https://x/wiki/Compact_carbine"},
          "i-gun-preset":{"id":"i-gun-preset","types":["preset"],"wikiLink":"https://x/wiki/Compact_carbine",
            "containsItems":[{"item":"i-gun","count":1},{"item":"i-handguard","count":1}]},
          "i-handguard":{"id":"i-handguard","types":["mods"],"wikiLink":"https://x/wiki/Handguard"},
          "i-round":{"id":"i-round","types":["ammo"],"wikiLink":"https://x/wiki/Heavy_round"},
          "i-ammo-box":{"id":"i-ammo-box","types":["ammoBox"],"wikiLink":"https://x/wiki/Heavy_round_box","containsItems":[{"item":"i-round","count":30}]},
          "i-plain":{"id":"i-plain","types":["barter"],"wikiLink":"https://x/wiki/Plain_gift"},
          "i-start":{"id":"i-start","types":["barter"],"wikiLink":"https://x/wiki/Starter"},
          "i-offer":{"id":"i-offer","types":["mods"],"wikiLink":"https://x/wiki/Offer_scope"},
          "i-offer-part":{"id":"i-offer-part","types":["mods"],"wikiLink":"https://x/wiki/Offer_part"},
          "i-fail":{"id":"i-fail","types":["barter"],"wikiLink":"https://x/wiki/Fail_item"}
        }}}
        """);
        var feed = TarkovFeedItems.Parse(itemsDocument.RootElement.GetProperty("data").GetProperty("items"));
        var catalog = new[]
        {
            new CatalogItemRef(1, "i-gun", "Compact carbine", true),
            new CatalogItemRef(2, "i-handguard", "Handguard", true),
            new CatalogItemRef(3, "i-round", "Heavy round", true),
            new CatalogItemRef(4, "i-plain", "Plain gift", true),
            new CatalogItemRef(5, "i-start", "Starter", true),
            new CatalogItemRef(6, "i-offer", "Offer scope", true),
            new CatalogItemRef(7, "i-offer-part", "Offer part", true),
            new CatalogItemRef(8, "i-fail", "Fail item", true),
            new CatalogItemRef(9, "i-money", "Roubles", true)
        };
        return (JsonDocument.Parse(TasksJson), JsonDocument.Parse(TextsJson), feed, FeedItemMatcher.Create(feed, catalog));
    }

    [Fact]
    public void The_feed_becomes_rows_with_money_left_out_and_every_form_of_a_reward_marked()
    {
        var (tasks, texts, feed, matcher) = Parse(out var itemsDocument);
        using var _1 = tasks;
        using var _2 = texts;
        using var _3 = itemsDocument;
        var quests = TarkovQuestSyncClient.Convert(
            tasks.RootElement,
            texts.RootElement,
            new Dictionary<string, string> { ["m1"] = "Customs" },
            new Dictionary<string, string> { ["tr1"] = "Prapor" },
            feed,
            matcher,
            DateTimeOffset.UnixEpoch);

        // q2 has no English text and q3 has an unknown trader.
        var quest = Assert.Single(quests);
        Assert.Equal(("q1", "Sample Quest", "Prapor", "Customs"), (quest.TaskId, quest.Name, quest.TraderName, quest.MapName));
        // Only what the quest gives when it is finished, and not the money.
        Assert.Equal([4L], JsonSerializer.Deserialize<long[]>(quest.RewardItemPageIdsJson)!);
        // The base weapon and the parts of the preset, the rounds of the ammo box, the start and failure items and
        // the unlocked offer with its parts are all "related": none may be a wrong answer.
        Assert.Equal([1L, 2L, 3L, 4L, 5L, 6L, 7L, 8L], JsonSerializer.Deserialize<long[]>(quest.RelatedItemPageIdsJson)!);
        var objectives = JsonSerializer.Deserialize<JsonElement>(quest.ObjectivesJson);
        Assert.Equal(2, objectives.GetArrayLength());
        Assert.Equal("Eliminate Scavs on Customs", objectives[0].GetProperty("text").GetString());
        Assert.Equal(["Customs"], objectives[0].GetProperty("maps").EnumerateArray().Select(map => map.GetString()));
        Assert.True(objectives[1].GetProperty("optional").GetBoolean());
        Assert.Contains("\"q0\"", quest.RequirementsJson);
    }

    private sealed class QuestFeed : HttpMessageHandler, IHttpClientFactory
    {
        public bool TasksFail { get; set; }

        public HttpClient CreateClient(string name) =>
            new(this, disposeHandler: false) { BaseAddress = new Uri("https://json.tarkov.dev/") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/tasks", StringComparison.Ordinal) && TasksFail)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            var json = path switch
            {
                var value when value.EndsWith("/tasks_en", StringComparison.Ordinal) => TextsJson,
                var value when value.EndsWith("/tasks", StringComparison.Ordinal) => TasksJson,
                var value when value.EndsWith("/maps_en", StringComparison.Ordinal) => """{"data":{"m1 Name":"Customs"}}""",
                var value when value.EndsWith("/traders_en", StringComparison.Ordinal) => """{"data":{"tr1 Nickname":"Prapor"}}""",
                _ => """{"data":{"items":{"i-plain":{"id":"i-plain","types":["barter"],"wikiLink":"https://x/wiki/Plain_gift"}}}}"""
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact]
    public async Task A_failed_download_keeps_the_stored_quests_and_a_good_one_replaces_them()
    {
        await using var catalog = new TestCatalog();
        catalog.AddFeedQuest(new FeedQuest { TaskId = "old", Name = "Old Quest", TraderName = "Prapor" });
        await catalog.SaveAsync(TestContext.Current.CancellationToken);
        var web = new QuestFeed { TasksFail = true };
        using var feedSource = new TarkovFeedSource(web);
        var client = new TarkovQuestSyncClient(
            web, feedSource, catalog, TestCatalog.CreateGenerator(catalog), NullLogger<TarkovQuestSyncClient>.Instance);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.SyncQuestsAsync(TestContext.Current.CancellationToken));
        await using (var db = catalog.CreateDbContext())
        {
            Assert.Equal(["Old Quest"], await db.FeedQuests.Select(quest => quest.Name).ToListAsync(TestContext.Current.CancellationToken));
        }

        web.TasksFail = false;
        await client.SyncQuestsAsync(TestContext.Current.CancellationToken);
        await using (var db = catalog.CreateDbContext())
        {
            Assert.Equal(["Sample Quest"], await db.FeedQuests.Select(quest => quest.Name).ToListAsync(TestContext.Current.CancellationToken));
        }
    }

    private sealed class RecordingLogger : ILogger<CatalogSyncJob>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    [Fact]
    public async Task A_failed_quest_download_is_only_a_warning_and_the_rest_goes_on()
    {
        var logger = new RecordingLogger();
        var rest = 0;

        await CatalogSyncJob.TrySyncQuestsAsync(
            _ => throw new HttpRequestException("The feed is down."), logger, TestContext.Current.CancellationToken);
        rest++;

        Assert.Equal(1, rest);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);

        // An HTTP timeout is also an OperationCanceledException: a warning too. A cancelled run still stops.
        await CatalogSyncJob.TrySyncQuestsAsync(
            _ => throw new TaskCanceledException("timeout"), logger, TestContext.Current.CancellationToken);
        Assert.Equal(2, logger.Entries.Count);
        await Assert.ThrowsAsync<OperationCanceledException>(() => CatalogSyncJob.TrySyncQuestsAsync(
            _ => throw new OperationCanceledException(), logger, new CancellationToken(canceled: true)));
    }
}
