using System.Text.Json;

namespace TenThousandHours.Questions;

/// <summary>
/// The stat keys of the feed values the supplies questions use (T26), and how to read the list values. The rows
/// are made by <see cref="TenThousandHours.Services.FeedStatTable"/>.
/// </summary>
internal static class SupplyStats
{
    public const string MedkitHp = "medkit_hp";
    public const string MedkitMaxHeal = "medkit_max_heal";
    public const string HpCostLightBleed = "hp_cost_light_bleed";
    public const string HpCostHeavyBleed = "hp_cost_heavy_bleed";
    public const string Cures = "cures";
    public const string Uses = "uses_count";
    public const string PainkillerEnergy = "painkiller_energy";
    public const string PainkillerHydration = "painkiller_hydration";
    public const string StimEffects = "stim_effects";
    public const string FoodEnergy = "food_energy";
    public const string FoodHydration = "food_hydration";
    public const string Fragments = "grenade_fragments";
    public const string ExplosionRadius = "grenade_explosion_radius";

    public const string LightBleeding = "LightBleeding";
    public const string HeavyBleeding = "HeavyBleeding";
    public const string Fracture = "Fracture";
    public const string LostLimb = "LostLimb";
    public const string Contusion = "Contusion";
    public const string Pain = "Pain";

    /// <summary>What the feed says the item cures, or null when the feed has no list for it.</summary>
    public static IReadOnlySet<string>? ReadCures(QuizItem item) =>
        item.Texts.TryGetValue(Cures, out var json) ? ReadStrings(json) : null;

    public static bool HasCure(QuizItem item, string cure) => ReadCures(item)?.Contains(cure) == true;

    internal static IReadOnlySet<string>? ReadStrings(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Array
                ? document.RootElement
                    .EnumerateArray()
                    .Where(element => element.ValueKind == JsonValueKind.String)
                    .Select(element => element.GetString()!)
                    .ToHashSet(StringComparer.Ordinal)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>How a list of cures reads: "light bleeds and heavy bleeds".</summary>
    public static string DescribeCures(IEnumerable<string> cures)
    {
        var labels = cures.Select(CureLabel).Where(label => label is not null).Select(label => label!).ToArray();
        return labels.Length switch
        {
            0 => string.Empty,
            1 => labels[0],
            _ => string.Join(", ", labels[..^1]) + " and " + labels[^1]
        };
    }

    private static string? CureLabel(string cure) => cure switch
    {
        LightBleeding => "light bleeds",
        HeavyBleeding => "heavy bleeds",
        Fracture => "fractures",
        LostLimb => "destroyed limbs",
        Contusion => "contusion",
        Pain => "pain",
        _ => null
    };
}
