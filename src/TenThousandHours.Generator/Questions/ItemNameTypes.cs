namespace TenThousandHours.Questions;

/// <summary>
/// Which items can be the subject of "Name this item" and get a clean picture (plan section 3.5): an allow-list of
/// wiki item types, a deny list of types that "look like 90 others", and name patterns. The deny list wins. Plain data
/// and plain functions, so the picture sync (T46) and the question source (T53) share one definition.
/// </summary>
internal static class ItemNameTypes
{
    /// <summary>All firearm types, then the other types whose items are told apart by their picture.</summary>
    public static readonly string[] Allowed =
    [
        .. ItemTypes.Guns,
        "Electronics", "Valuable", "Household item", "Building material", "Medical supply", "Tool",
        "Flammable material", "Energy element", "Info item", "Other", "Food", "Drink", "Medkit", "Backpack", "Helmet",
        "Armor vest", "Armored chest rig", "Headset", "Night vision device", "Thermal vision sight", "Scope",
        "Assault scope", "Reflex sight", "Compact reflex sight", "Suppressor", "Foregrip", "Tactical combo device"
    ];

    /// <summary>Types that are never used, even when they are also listed as allowed.</summary>
    public static readonly string[] Denied =
    [
        "Mount", "Iron sight", "Handguard", "Barrel", "Gas block", "Receiver", "Dust cover", "Charging handle",
        "Auxiliary part", "Magazine", "Muzzle adapter", "Flash hider/muzzle brake", "Pistol grip", "Stock", "Chassis",
        "Slide", "Bipod", "Helmet mount", "Head Mount", "Heavy Armor plate", "Light Armor plate", "Armor plate",
        "Additional armor", "Round", "Slug", "Buckshot", "Mask", "Cap", "Hat", "Beanie", "Bandana", "Goggles", "Visor",
        "Injector", "Container", "Secure container"
    ];

    /// <summary>
    /// Names with a word that starts with one of these (any case) are never used: "Rail", "Railed" and "Ring" count, but
    /// "Springfield", "Earring", "Hearing" and "herring" do not (T53: a plain substring caught those).
    /// </summary>
    public static readonly string[] DeniedNameParts = ["rail", "mount", "adapter", "picatinny", "cover", "plate", "ring", "panel"];

    private static readonly HashSet<string> AllowedSet = Build(Allowed);
    private static readonly HashSet<string> DeniedSet = Build(Denied);

    public static bool IsAllowedType(string? type) =>
        !string.IsNullOrWhiteSpace(type) && AllowedSet.Contains(Key(type)) && !DeniedSet.Contains(Key(type));

    public static bool IsDeniedName(string? name) => HasWordStartingWith(name, DeniedNameParts);

    /// <summary>True when a word of the name starts with one of the parts (any case). A word starts after a non-letter.</summary>
    public static bool HasWordStartingWith(string? name, IEnumerable<string> parts)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        foreach (var part in parts)
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                continue;
            }

            for (var index = name.IndexOf(part, StringComparison.OrdinalIgnoreCase);
                 index >= 0;
                 index = name.IndexOf(part, index + 1, StringComparison.OrdinalIgnoreCase))
            {
                if (index == 0 || !char.IsLetter(name[index - 1]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>True when an item of this wiki type and name may be shown for "Name this item".</summary>
    public static bool IsAllowed(string? type, string? name) => IsAllowedType(type) && !IsDeniedName(name);

    private static string Key(string type) => ItemTypes.Normalize(type.Trim());

    private static HashSet<string> Build(IEnumerable<string> types) =>
        new(types.Select(Key), StringComparer.OrdinalIgnoreCase);
}
