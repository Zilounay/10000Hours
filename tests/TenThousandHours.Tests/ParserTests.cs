using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

public sealed class ParserTests
{
    private static ParsedStat Stat(string wikitext, string key) =>
        WikiCatalogParser.ParseInfobox(wikitext)!.Stats.Single(stat => stat.Key == key);

    [Theory]
    [InlineData("0.012 kg", 0.012, "kg")]
    [InlineData("945 m/s", 945, "m/s")]
    [InlineData("1,200 rounds", 1200, "rounds")]
    [InlineData("49", 49, null)]
    [InlineData("-5", -5, null)]
    [InlineData("+5", 5, null)]
    [InlineData(".5 kg", 0.5, "kg")]
    public void Parses_numbers_and_units(string raw, double number, string? unit)
    {
        var stat = Stat($"{{{{Infobox item\n|damage = {raw}\n}}}}", "damage");
        Assert.Equal(number, stat.NumericValue!.Value, 6);
        Assert.Equal(unit, stat.Unit);
    }

    [Theory]
    [InlineData("250 g", 0.25)]
    [InlineData("2 lbs", 0.90718474)]
    [InlineData("1.5 kg", 1.5)]
    public void Normalizes_weight_to_kilograms(string raw, double kilograms)
    {
        var stat = Stat($"{{{{Infobox item\n|weight = {raw}\n}}}}", "weight");
        Assert.Equal(kilograms, stat.NumericValue!.Value, 6);
        Assert.Equal("kg", stat.Unit);
    }

    [Fact]
    public void Text_values_have_no_number_and_markup_is_cleaned()
    {
        var stat = Stat("{{Infobox item\n|feedfailure = <font color=\"red\">High</font>\n}}", "feedfailure");
        Assert.Null(stat.NumericValue);
        Assert.Equal("High", stat.TextValue);
    }

    [Fact]
    public void Short_name_is_not_treated_as_a_stat()
    {
        var infobox = WikiCatalogParser.ParseInfobox("{{Infobox item\n|shortname = M855A1\n|damage = 49\n}}")!;
        Assert.DoesNotContain(infobox.Stats, stat => stat.Key == "shortname");
        Assert.Equal("M855A1", infobox.Fields["shortname"]);
    }
}
