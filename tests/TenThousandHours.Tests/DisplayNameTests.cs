using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

public sealed class DisplayNameTests
{
    [Fact]
    public void Uses_short_name_when_present() =>
        Assert.Equal("M855A1", QuizQuestionGenerator.GetQuestionItemDisplayName("5.56x45mm M855A1", "M855A1", "44"));

    [Theory]
    [InlineData("5.56x45mm M855A1", "44", "5.56x45mm M855A1")]
    [InlineData("Glock 17 9x19 pistol", "17", "Glock 9x19 pistol")]
    [InlineData("Glock 17 9x19 pistol", "9", "Glock 17 9x19 pistol")]
    [InlineData("Glock 17 9x19 pistol", null, "Glock 17 9x19 pistol")]
    [InlineData("AK-74M 5.45x39 assault rifle", "5.45", "AK-74M 5.45x39 assault rifle")]
    public void Removes_only_the_exact_answer_value(string name, string? answer, string expected) =>
        Assert.Equal(expected, QuizQuestionGenerator.GetQuestionItemDisplayName(name, null, answer));

    [Fact]
    public void Never_returns_a_placeholder_even_if_the_name_is_only_the_answer()
    {
        var result = QuizQuestionGenerator.GetQuestionItemDisplayName("30", null, "30");
        Assert.Equal("30", result);
        Assert.NotEqual("this item", result);
    }

    [Fact]
    public void Keeps_long_names_whole() =>
        Assert.Equal(
            "Spiritus Systems LV-119 Plate Carrier (MultiCam Black)",
            QuizQuestionGenerator.GetQuestionItemDisplayName("Spiritus Systems LV-119 Plate Carrier (MultiCam Black)", null, "28"));
}
