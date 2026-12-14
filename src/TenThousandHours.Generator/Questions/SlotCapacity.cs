using System.Globalization;
using System.Text.RegularExpressions;

namespace TenThousandHours.Questions;

/// <summary>
/// The number of slots inside a backpack, rig, case or secure container (not the cells it takes in the stash,
/// that is the <c>grid</c> stat). The feed value (<see cref="FeedStatKey"/>, from <c>properties.capacity</c>) wins;
/// the wiki text is the fallback, so a value is not lost while the feed has none. This is decided here, when
/// asking, and not when storing: both values stay in the catalog.
/// </summary>
internal static partial class SlotCapacity
{
    public const string FeedStatKey = "capacity_slots";

    public static double? Read(QuizItem item)
    {
        if (item.Numbers.TryGetValue(FeedStatKey, out var fromFeed) && fromFeed > 0)
        {
            return fromFeed;
        }

        return FromWiki(item.Texts, item.Numbers);
    }

    /// <summary>
    /// The three ways the wiki says it: "4x5 grid (20 slots)" (also "5x6 (30 slots)") in the <c>slots</c> field of
    /// backpacks and secure containers; "35 slots 1x 5x5 grid 2x 1x2 grid" in the same field of backpacks with
    /// several grids (and "20 Slots" of rigs); "Provides 64 inventory slots while only taking up 16" in the
    /// <c>effect</c> of cases. A rig's number alone ("6") is read as the count.
    /// </summary>
    public static double? FromWiki(
        IReadOnlyDictionary<string, string> texts,
        IReadOnlyDictionary<string, double> numbers)
    {
        if (texts.TryGetValue("slots", out var slots) && ParseText(slots) is { } fromSlots)
        {
            return fromSlots;
        }

        if (numbers.TryGetValue("slots", out var number) && number > 0)
        {
            return number;
        }

        return texts.TryGetValue("effect", out var effect) ? ParseText(effect) : null;
    }

    internal static double? ParseText(string text)
    {
        foreach (var regex in new[] { InBracketsRegex(), LeadingRegex(), ProvidesRegex() })
        {
            var match = regex.Match(text);
            if (match.Success
                && double.TryParse(match.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                && value > 0)
            {
                return value;
            }
        }

        return null;
    }

    [GeneratedRegex(@"\((?<n>\d+)\s*slots?\)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex InBracketsRegex();

    [GeneratedRegex(@"^\s*(?<n>\d+)\s*slots?\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LeadingRegex();

    [GeneratedRegex(@"Provides\s+(?<n>\d+)\s+inventory\s+slots?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ProvidesRegex();
}
