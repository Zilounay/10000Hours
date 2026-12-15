using System.Globalization;
using TenThousandHours.Questions;
using TenThousandHours.Questions.Sources;
using Xunit;

namespace TenThousandHours.Tests;

public sealed class TraderLevelQuestionTests
{
    private static readonly string[] Named = ["Prapor", "Therapist", "Skier", "Peacekeeper", "Mechanic", "Ragman", "Jaeger"];

    private static QuestionCatalog World()
    {
        var levels = new List<QuizTraderLevel>();
        for (var index = 0; index < Named.Length; index++)
        {
            for (var level = 1; level <= 4; level++)
            {
                // Different values per trader, except Ragman and Jaeger which share reputation.
                var reputation = level == 1 ? 0 : (level * level * 0.3) + (index % 5 * 0.05);
                levels.Add(new QuizTraderLevel(Named[index], Named[index], level, 4, level * 10 + index, reputation));
            }
        }

        levels.AddRange(Enumerable.Range(0, 3).Select(level =>
            new QuizTraderLevel("fence", "Fence", level, 3, 1, 6)));
        levels.AddRange(Enumerable.Range(1, 3).Select(level =>
            new QuizTraderLevel("ref", "Ref", level, 3, 1, 1.5)));
        levels.Add(new QuizTraderLevel("lightkeeper", "Lightkeeper", 1, 1, 1, 0.5));
        return new QuestionCatalog([], []) { TraderLevels = levels };
    }

    private static IEnumerable<(string Kind, GeneratedQuizQuestion Question)> Sweep(QuestionCatalog catalog)
    {
        foreach (var kind in new TraderLevelSource().CreateGroups(catalog).Single().Kinds)
        {
            for (var subject = 0; subject < kind.PoolSize; subject++)
            {
                for (var seed = 0; seed < 5; seed++)
                {
                    var question = kind.Ask(subject, new Random(seed));
                    Assert.NotNull(question);
                    yield return (kind.Name, question);
                }
            }
        }
    }

    [Fact]
    public void Both_kinds_have_one_question_per_level_two_and_up_of_the_seven_traders()
    {
        var sizes = TraderLevelSource.PoolSizes(World());
        Assert.Equal(21, sizes["reputation"]);
        Assert.Equal(21, sizes["player-level"]);
    }

    [Fact]
    public void Fence_Ref_and_one_level_traders_are_never_asked_about_or_used_as_answers()
    {
        foreach (var (_, question) in Sweep(World()))
        {
            Assert.DoesNotContain("Fence", question.Question);
            Assert.DoesNotContain("Ref ", question.Question);
            Assert.DoesNotContain("Lightkeeper", question.Question);
            Assert.DoesNotContain(question.Answers, answer => answer.Label is "6.00" or "1.50");
        }
    }

    [Fact]
    public void Reputation_has_two_decimals_names_the_loyalty_level_and_has_one_right_answer()
    {
        var questions = Sweep(World()).Where(entry => entry.Kind == "reputation").Select(entry => entry.Question).ToArray();
        Assert.All(questions, question =>
        {
            Assert.Matches(@"^What reputation do you need for loyalty level [234] with \w+\?$", question.Question);
            Assert.Equal(4, question.Answers.Count);
            Assert.All(question.Answers, answer => Assert.Matches(@"^\d+\.\d\d$", answer.Label));
        });
        var prapor = World().TraderLevels.Single(level => level.TraderId == "Prapor" && level.Level == 3);
        var asked = Sweep(World()).First(entry => entry.Question.Question.Contains("level 3 with Prapor") && entry.Kind == "reputation");
        Assert.Equal(
            prapor.RequiredReputation.ToString("0.00", CultureInfo.InvariantCulture),
            asked.Question.Answers[asked.Question.CorrectAnswerIndex].Label);
    }

    [Fact]
    public void Player_level_answers_are_whole_numbers_above_zero()
    {
        var questions = Sweep(World()).Where(entry => entry.Kind == "player-level").Select(entry => entry.Question).ToArray();
        Assert.NotEmpty(questions);
        Assert.All(questions, question =>
        {
            Assert.StartsWith("What player level do you need for loyalty level", question.Question);
            Assert.All(question.Answers, answer => Assert.True(int.Parse(answer.Label, CultureInfo.InvariantCulture) >= 1));
        });
    }

    [Fact]
    public void All_four_answers_always_differ()
    {
        foreach (var (_, question) in Sweep(World()))
        {
            Assert.Equal(4, question.Answers.Select(answer => answer.Label).Distinct().Count());
        }
    }

    [Fact]
    public void Other_traders_values_at_the_same_level_are_used_first()
    {
        var catalog = World();
        var level3 = catalog.TraderLevels.Where(level => level.Level == 3 && level.TraderId != "fence" && level.TraderId != "ref")
            .Select(level => level.RequiredPlayerLevel.ToString(CultureInfo.InvariantCulture)).ToHashSet();
        var asked = Sweep(catalog).Where(entry => entry.Kind == "player-level" && entry.Question.Question.Contains("level 3 "));
        Assert.All(asked, entry => Assert.All(entry.Question.Answers, answer => Assert.Contains(answer.Label, level3)));
    }
}
