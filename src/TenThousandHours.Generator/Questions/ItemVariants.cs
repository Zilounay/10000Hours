using System.Text.RegularExpressions;

namespace TenThousandHours.Questions;

/// <summary>
/// Colour variants of one item ("Camelbak Tri-Zip assault backpack (Foliage)" and "(MultiCam)"): the wiki lists each as
/// a page of its own, but to a player they are one item. Used wherever a question must not show two of them
/// (T22 slots, T25 well-known items).
/// </summary>
internal static partial class ItemVariants
{
    /// <summary>
    /// The name without its trailing bracket: the same text for all variants of an item. Brackets that are part of
    /// what the item is stay: a count or size ("(20 pcs)", "(400ml)", "(6x4)", "(1:1)"), a protection level
    /// ("(Level III)"), a role or setting ("(Infantry)", "(Reduced delay)", "(Sniper)"), a position or form ("(Front)",
    /// "(folded)", "(Large)").
    /// <para>
    /// Decision: strip every other bracket, instead of listing the colours. The wiki has about 400 different
    /// bracket texts, most of them colours and patterns, and a new one appears with every patch; the few that are not
    /// colours are easy to list. A wrong strip is also the milder mistake: two different items count as one, so one
    /// of them is asked less often, whereas a missed variant shows the same backpack twice in a question.
    /// A caller that can compare a value must still call two items variants only when the key <b>and</b> the value
    /// are equal (so "Gamma" and "Gamma (Loui Peeton)" merge, but a version with other numbers does not).
    /// </para>
    /// </summary>
    public static string GetVariantKey(string name)
    {
        var trimmed = ItemNames.CollapseSpaces(name);
        var match = TrailingBracketRegex().Match(trimmed);
        if (!match.Success || IsPartOfTheItem(match.Groups["text"].Value))
        {
            return trimmed;
        }

        var key = trimmed[..match.Index].TrimEnd();
        return key.Length == 0 ? trimmed : key;
    }

    private static bool IsPartOfTheItem(string text) => NotAColourRegex().IsMatch(text.Trim());

    [GeneratedRegex(@"\s*\((?<text>[^()]*)\)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingBracketRegex();

    [GeneratedRegex(
        @"^(\d|level\b|lvl\b|class\b|gen\b|mk\b|reduced\b|increased\b|infantry\b|sniper\b|evasion\b|small\b|large\b|long\b|short\b|front\b|back\b|side\b|folded\b|unfolded\b|press\b|issued\b|quest item\b)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NotAColourRegex();
}
