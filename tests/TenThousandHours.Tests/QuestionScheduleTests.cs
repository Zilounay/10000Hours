using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using TenThousandHours.Questions;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>The cycle of categories (T21).</summary>
public sealed class QuestionScheduleTests
{
    private static readonly QuestionSchedule Plan = Create(TestCatalog.PlanWeights, QuestionWeights.Categories);

    private static QuestionSchedule Create(IReadOnlyDictionary<string, int> weights, IEnumerable<string> categories) =>
        QuestionSchedule.Create(new QuestionWeights(weights), categories);

    private static QuestionWeights Weights(params (string Category, int Weight)[] weights) =>
        new(weights.ToDictionary(weight => weight.Category, weight => weight.Weight));

    [Fact]
    public void A_cycle_holds_each_category_exactly_as_often_as_its_weight()
    {
        Assert.Equal(34, Plan.Cycle.Count);
        foreach (var (category, weight) in TestCatalog.PlanWeights)
        {
            Assert.Equal(weight, Plan.Cycle.Count(slot => slot == category));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(89_860_812)]
    public void Any_stretch_as_long_as_the_cycle_has_the_exact_counts(long firstRound)
    {
        var counts = Enumerable.Range(0, Plan.Cycle.Count)
            .GroupBy(offset => Plan.At(firstRound + offset).Category)
            .ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(TestCatalog.PlanWeights.Where(weight => weight.Value > 0).OrderBy(weight => weight.Key), counts.OrderBy(count => count.Key));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Categories_and_families_are_spread_also_where_cycles_meet(bool withQuests)
    {
        var schedule = withQuests
            ? Plan
            : Create(TestCatalog.PlanWeights, QuestionWeights.Categories.Except(["quests"]));
        var lastByCategory = new Dictionary<string, long>();
        var lastByFamily = new Dictionary<int, long>();
        for (long round = 0; round < schedule.Cycle.Count * 3; round++)
        {
            var category = schedule.At(round).Category;
            if (lastByCategory.TryGetValue(category, out var last))
            {
                Assert.True(round - last - 1 >= 5, $"{category}: only {round - last - 1} other questions in between");
            }

            lastByCategory[category] = round;
            for (var family = 0; family < QuestionWeights.Families.Count; family++)
            {
                if (!QuestionWeights.Families[family].Contains(category))
                {
                    continue;
                }

                if (lastByFamily.TryGetValue(family, out last))
                {
                    Assert.True(round - last - 1 >= 2, $"family of {category}: only {round - last - 1} in between");
                }

                lastByFamily[family] = round;
            }
        }
    }

    [Fact]
    public void Each_category_counts_its_own_turns_without_a_gap()
    {
        var turns = new Dictionary<string, long>();
        for (var round = 89_860_000L; round < 89_860_400; round++)
        {
            var (category, turn) = Plan.At(round);
            if (turns.TryGetValue(category, out var last))
            {
                Assert.Equal(last + 1, turn);
            }

            turns[category] = turn;
            Assert.Equal(turn + 1, Plan.NextTurn(category, round));
        }
    }

    [Fact]
    public void A_weight_of_zero_and_a_category_without_a_source_are_left_out()
    {
        var schedule = QuestionSchedule.Create(
            Weights(("ammo", 2), ("parts", 0), ("quests", 3), ("weight", 1)),
            ["ammo", "parts", "weight"]);
        Assert.Equal(["ammo", "weight"], schedule.Cycle.Distinct().Order());
        Assert.Equal(3, schedule.Cycle.Count);
    }

    [Fact]
    public void The_order_of_the_settings_does_not_matter()
    {
        var reversed = TestCatalog.PlanWeights.Reverse().ToDictionary(weight => weight.Key, weight => weight.Value);
        Assert.Equal(Plan.Cycle, Create(reversed, QuestionWeights.Categories).Cycle);
    }

    [Fact]
    public void Wrong_weights_are_refused()
    {
        Assert.Contains("ammunition", Assert.Throws<ArgumentException>(() => Weights(("ammunition", 1))).Message);
        Assert.Contains("negative", Assert.Throws<ArgumentException>(() => Weights(("ammo", 2), ("parts", -1))).Message);
        Assert.Throws<ArgumentException>(() => Weights(("ammo", 0), ("parts", 0)));
        Assert.Throws<ArgumentException>(() => Weights());
        Assert.Throws<ArgumentException>(
            () => QuestionWeights.FromConfiguration(new ConfigurationBuilder().Build()));

        // Only categories without questions are on.
        Assert.Throws<ArgumentException>(() => QuestionSchedule.Create(Weights(("quests", 3)), ["ammo"]));
    }

    [Fact]
    public void Appsettings_has_the_decided_weights()
    {
        var weights = QuestionWeights.FromConfiguration(
            new ConfigurationBuilder().AddJsonFile(GetAppSettingsPath()).Build());
        foreach (var category in QuestionWeights.Categories)
        {
            Assert.Equal(TestCatalog.PlanWeights[category], weights[category]);
        }
    }

    private static string GetAppSettingsPath([CallerFilePath] string testFile = "") =>
        Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(testFile)!, "..", "..", "src", "TenThousandHours.Generator", "appsettings.json"));
}
