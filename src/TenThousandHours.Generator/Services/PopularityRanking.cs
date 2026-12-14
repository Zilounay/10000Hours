using TenThousandHours.Data;
using TenThousandHours.Questions;

namespace TenThousandHours.Services;

/// <summary>What the feeds say about one catalog item.</summary>
/// <param name="FleaOffers">Offers on the flea market at the last scan; null when it is never offered there.</param>
/// <param name="Previous">The stored tier; null the first time.</param>
public sealed record PopularityInput(
    long PageId,
    string Name,
    string Type,
    double? FleaOffers,
    bool SoldByTrader,
    ItemUses Uses,
    PopularityTier? Previous);

public readonly record struct PopularityResult(PopularityTier Tier, double Score);

/// <summary>
/// Types that are ranked together, and which share of them is known and which is familiar; the rest is obscure. This is
/// how much the type counts: most rifles are known to players, most gas blocks are not.
/// </summary>
internal sealed record PopularityGroup(string Name, double Known, double Familiar, params string[] Types);

/// <summary>
/// Gives every item a score and a tier. The score is only comparable within a group of types; the tier follows from
/// the place in the group.
/// </summary>
public static class PopularityRanking
{
    /// <summary>
    /// How far a score must be past the border before an item that already has a tier changes it. The number of flea
    /// offers changes all the time; 0.6 is half as many offers more (or a third fewer) with nothing else changed.
    /// </summary>
    public const double Margin = 0.6;

    private const double UsesWeight = 1.2;
    private const double PresetsWeight = 1.0;
    private const double TraderBonus = 0.5;

    // Clothing, masks, helmet parts, flares and every new type: each type on its own.
    private const double DefaultKnown = 0.25;
    private const double DefaultFamiliar = 0.40;

    internal static readonly PopularityGroup[] Groups =
    [
        new("assault rifles", 0.65, 0.25, ItemTypes.AssaultRifle),
        new("carbines", 0.55, 0.30, ItemTypes.AssaultCarbine),
        new("submachine guns", 0.65, 0.25, ItemTypes.SubmachineGun),
        new("machine guns", 0.70, 0.30, ItemTypes.LightMachineGun),
        new("marksman rifles", 0.65, 0.25, ItemTypes.MarksmanRifle),
        new("bolt-action rifles", 0.65, 0.25, "Bolt-action rifle"),
        new("pistols", 0.50, 0.35, "Pistol", "Revolver"),
        new("shotguns", 0.60, 0.30, "Shotgun", "Revolver shotgun"),
        new("launchers", 0.50, 0.40, ItemTypes.Launchers),
        new("rounds", 0.40, 0.35, "Round"),
        new("shotgun shells", 0.35, 0.40, "Slug", ItemTypes.Buckshot, "Flashbang round"),
        new("foregrips", 0.40, 0.35, ItemTypes.Foregrips),
        new("pistol grips", 0.25, 0.35, ItemTypes.PistolGrips),
        new("stocks", 0.20, 0.35, ItemTypes.Stocks),
        new("muzzle devices", 0.20, 0.35, "Flash hider/muzzle brake", "Muzzle adapter"),
        new("suppressors", 0.30, 0.35, "Suppressor"),
        new("magazines", 0.30, 0.35, ItemTypes.Magazine),
        new("sights", 0.40, 0.35, "Reflex sight", "Compact reflex sight"),
        new("scopes", 0.40, 0.35, "Scope", "Assault scope", "Night vision scope", "Thermal vision sight"),
        new("tactical devices", 0.35, 0.40, "Tactical combo device", "Flashlight"),
        new("handguards", 0.20, 0.35, "Handguard"),
        new("barrels", 0.15, 0.35, "Barrel"),
        new("mounts", 0.10, 0.30, "Mount"),
        new("small gun parts", 0.10, 0.30,
            "Iron sight", "Gas block", "Charging handle", "Dust cover", "Receiver", "Slide", "Auxiliary part", "Bipod"),
        new("medkits", 0.85, 0.15, ItemTypes.Medkit),
        new("first aid", 0.80, 0.20, [ItemTypes.InjuryTreatment, .. ItemTypes.Painkillers]),
        new("injectors", 0.55, 0.35, ItemTypes.Injector),
        new("food and drink", 0.65, 0.30, ItemTypes.Provisions),
        new("grenades", 0.60, 0.30, ItemTypes.Grenades),
        new("electronics", 0.65, 0.25, "Electronics"),
        new("tools", 0.65, 0.25, "Tool"),
        new("valuables", 0.65, 0.25, "Valuable", "Currency"),
        new("info items", 0.60, 0.30, "Info item"),
        new("household items", 0.65, 0.25, "Household item"),
        new("building materials", 0.65, 0.25, "Building material"),
        new("flammables", 0.65, 0.25, "Flammable material"),
        new("batteries", 0.65, 0.25, "Energy element"),
        new("medical supplies", 0.65, 0.25, "Medical supply"),
        new("other items", 0.50, 0.35, "Other"),
        new("backpacks", 0.50, 0.35, ItemTypes.Backpack),
        new("armor vests", 0.50, 0.35, "Armor vest"),
        new("armored chest rigs", 0.45, 0.35, ItemTypes.ArmoredChestRig),
        new("chest rigs", 0.40, 0.35, ItemTypes.ChestRig),
        new("helmets", 0.45, 0.35, ItemTypes.Helmet),
        new("armor plates", 0.35, 0.40, "Heavy Armor plate", "Light Armor plate"),
        new("headsets", 0.45, 0.35, "Headset", "Helmet headset", "In-ear headset"),
        new("cases", 0.65, 0.20, ItemTypes.Container),
        new("secure containers", 0.70, 0.20, ItemTypes.SecureContainer),
        new("night and thermal vision", 0.50, 0.40, "Night vision device", "Thermal vision device"),
        new("melee weapons", 0.35, 0.40, "Melee weapon"),
        new("special items", 0.35, 0.40, "Special item"),
        new("figurines", 0.35, 0.45, "Tarko figurine")
    ];

    private static readonly Dictionary<string, PopularityGroup> GroupByType = Groups
        .SelectMany(group => group.Types.Select(type => (Type: type, Group: group)))
        .ToDictionary(pair => pair.Type, pair => pair.Group, StringComparer.Ordinal);

    /// <summary>The tier and score of every item. Items of a never-used type should not be passed in.</summary>
    public static IReadOnlyDictionary<long, PopularityResult> Rank(
        IEnumerable<PopularityInput> inputs,
        PopularityOverrides overrides)
    {
        var results = new Dictionary<long, PopularityResult>();
        foreach (var items in inputs.OrderBy(input => input.PageId).GroupBy(input => GroupOf(input.Type).Name))
        {
            RankGroup(GroupOf(items.First().Type), items.ToArray(), overrides, results);
        }

        return results;
    }

    internal static PopularityGroup GroupOf(string type) =>
        GroupByType.GetValueOrDefault(type) ?? new PopularityGroup(type, DefaultKnown, DefaultFamiliar);

    private static void RankGroup(
        PopularityGroup group,
        PopularityInput[] items,
        PopularityOverrides overrides,
        Dictionary<long, PopularityResult> results)
    {
        var offers = items.Where(item => item.FleaOffers is not null).Select(item => item.FleaOffers!.Value).Order().ToArray();
        var typicalOffers = offers.Length == 0 ? 0 : offers[offers.Length / 2];

        // Colour variants are one item to a player: they share the best score, one place in the ranking and one tier.
        var families = items
            .GroupBy(item => ItemVariants.GetVariantKey(item.Name), StringComparer.OrdinalIgnoreCase)
            .Select(family => (
                Items: family.ToArray(),
                Score: Math.Round(family.Max(item => Score(item, typicalOffers)), 3),
                Previous: family.Select(item => item.Previous).FirstOrDefault(tier => tier is not null)))
            .OrderByDescending(family => family.Score)
            .ToArray();
        var scores = families.Select(family => family.Score).ToArray();
        var knownCount = (int)Math.Round(scores.Length * group.Known, MidpointRounding.AwayFromZero);
        var familiarCount = (int)Math.Round(scores.Length * (group.Known + group.Familiar), MidpointRounding.AwayFromZero);
        var knownBorder = BorderAfter(scores, knownCount);
        var familiarBorder = BorderAfter(scores, familiarCount);
        foreach (var family in families)
        {
            var tier = TierOf(family.Score, knownBorder, familiarBorder, family.Previous);
            foreach (var item in family.Items)
            {
                results[item.PageId] = new PopularityResult(overrides.For(item.Name) ?? tier, family.Score);
            }
        }
    }

    /// <summary>
    /// Every doubling of the offers, of the uses (quests, barters, crafts, hideout levels) or of the presets counts about
    /// the same. An item that cannot be sold on the flea market has no offers to count (Altyn, Secure container Kappa): it
    /// gets the middle value of its group, as long as a trader sells it or anything in the feeds really uses it.
    /// </summary>
    internal static double Score(PopularityInput item, double typicalOffers)
    {
        var rest = UsesWeight * Math.Log2(1 + item.Uses.Total)
            + PresetsWeight * Math.Log2(1 + item.Uses.Presets)
            + (item.SoldByTrader ? TraderBonus : 0);
        var isUsed = item.SoldByTrader || item.Uses.Total >= 1 || item.Uses.Presets > 0;
        var offers = item.FleaOffers ?? (isUsed ? typicalOffers : 0);
        return Math.Log2(1 + offers) + rest;
    }

    internal static PopularityTier TierOf(
        double score,
        double knownBorder,
        double familiarBorder,
        PopularityTier? previous)
    {
        // Nothing in the feeds at all: an item that is only on the wiki.
        if (score <= 0)
        {
            return PopularityTier.Obscure;
        }

        var known = previous switch
        {
            null => knownBorder,
            PopularityTier.Known => knownBorder - Margin,
            _ => knownBorder + Margin
        };
        var familiar = previous switch
        {
            null => familiarBorder,
            PopularityTier.Obscure => familiarBorder + Margin,
            _ => familiarBorder - Margin
        };
        return score >= known ? PopularityTier.Known
            : score >= familiar ? PopularityTier.Familiar
            : PopularityTier.Obscure;
    }

    /// <summary>
    /// The border below the first <paramref name="count"/> scores, halfway to the next one. Items with the same score stay
    /// together, on the side where most of them are: 28 rounds with one offer and nothing else are all obscure, not
    /// all familiar because the border falls among them.
    /// </summary>
    internal static double BorderAfter(double[] descending, int count)
    {
        if (count > 0 && count < descending.Length && descending[count - 1] == descending[count])
        {
            var score = descending[count];
            var first = Array.FindIndex(descending, other => other == score);
            var end = Array.FindLastIndex(descending, other => other == score) + 1;
            count = count - first > end - count ? end : first;
        }

        return count <= 0 ? double.PositiveInfinity
            : count >= descending.Length ? double.NegativeInfinity
            : (descending[count - 1] + descending[count]) / 2;
    }
}
