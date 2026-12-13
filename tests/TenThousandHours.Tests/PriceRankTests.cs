using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

public sealed class PriceRankTests
{
    [Theory]
    [InlineData(292, "RUB")]
    [InlineData(12_000, "RUB")]
    [InlineData(450_000, "RUB")]
    [InlineData(809, "USD")]
    public void Correct_price_rank_is_uniform_over_1000_seeds(double price, string currency)
    {
        var ranks = new int[4];
        for (var seed = 0; seed < 1000; seed++)
        {
            var (prices, correctIndex) = QuizQuestionGenerator.BuildPriceChoices(price, currency, new Random(seed));
            Assert.Equal(4, prices.Length);
            Assert.Equal(4, prices.Distinct().Count());
            Assert.Equal(prices.Order().ToArray(), prices);
            Assert.All(prices, p => Assert.True(p > 0));
            ranks[correctIndex]++;
        }

        for (var rank = 0; rank < 4; rank++)
        {
            Assert.InRange(ranks[rank], 150, 350);
        }
    }

    [Fact]
    public void Tiny_prices_still_give_four_distinct_options()
    {
        for (var seed = 0; seed < 200; seed++)
        {
            var (prices, correctIndex) = QuizQuestionGenerator.BuildPriceChoices(1, "RUB", new Random(seed));
            Assert.Equal(4, prices.Distinct().Count());
            Assert.InRange(correctIndex, 0, 3);
        }
    }
}
