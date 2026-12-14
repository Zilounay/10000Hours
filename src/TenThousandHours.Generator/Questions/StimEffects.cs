using System.Globalization;
using System.Text.Json;

namespace TenThousandHours.Questions;

/// <summary>
/// One effect of an injector, as a player reads it.
/// </summary>
/// <param name="Family">
/// What the effect is about, without its direction ("skill:Endurance", "bleed", "pain"). Two effects of one family
/// are the same thing to a player, so a wrong answer never has the family of the right one, whatever its sign.
/// </param>
/// <param name="Benefit">True: it helps. False: it is a side effect (a cost of the injector).</param>
/// <param name="Text">
/// Short plain text with the value and duration where they matter: "Endurance +20 for 3 min". Null for an effect
/// that has no English text (the game's hidden or technical ones), which is never shown.
/// </param>
/// <param name="Phrase">A benefit as the end of a question: "Which injector {phrase}?".</param>
internal sealed record StimEffect(string Family, bool Benefit, string? Text, string? Phrase);

/// <summary>An injector with its effects, merged and sorted into benefits and side effects.</summary>
/// <param name="HasRandomEffects">Some effects only happen with a chance (the cocktails): never asked about.</param>
internal sealed record Injector(QuizItem Item, IReadOnlyList<StimEffect> Effects, bool HasRandomEffects, bool HasStimEffects)
{
    /// <summary>Every family the injector has in any form, shown or not, benefit or side effect.</summary>
    public IReadOnlySet<string> Families { get; } = Effects.Select(effect => effect.Family).ToHashSet(StringComparer.Ordinal);

    public IEnumerable<StimEffect> Benefits => Effects.Where(effect => effect.Benefit && effect.Text is not null);

    public IEnumerable<StimEffect> SideEffects => Effects.Where(effect => !effect.Benefit && effect.Text is not null);
}

/// <summary>
/// Reads <c>cures</c> and <c>stimEffects</c> of an injector (stored as JSON by the feed-stat mechanism). Checked
/// against the wiki text of every injector: skills, rates, durations and delays agree, except the energy rate of
/// SJ1 (feed -0.25, wiki -0.2/s), which is kept as a hidden effect (it still counts as "has this effect").
/// </summary>
internal static class StimEffects
{
    private static readonly (string Item, string Family)[] Disputed =
    [
        ("SJ1 TGLabs combat stimulant injector", "energyrate")
    ];

    private static readonly Dictionary<string, string> SkillNames = new(StringComparer.Ordinal)
    {
        ["StressResistance"] = "Stress resistance",
        ["MagDrills"] = "Magazine drills"
    };

    /// <summary>Null when the item is not an injector the feed knows.</summary>
    public static Injector? Read(QuizItem item)
    {
        if (!item.Texts.TryGetValue(SupplyStats.StimEffects, out var json))
        {
            return null;
        }

        var cures = SupplyStats.ReadCures(item) ?? new HashSet<string>();
        var effects = new List<StimEffect>();
        var hasRandom = false;
        var bleedSeconds = 0.0;
        var stops = new HashSet<string>(cures.Where(cure => cure is SupplyStats.LightBleeding or SupplyStats.HeavyBleeding));

        JsonElement list;
        try
        {
            using var document = JsonDocument.Parse(json);
            list = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }

        var count = 0;
        if (list.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in list.EnumerateArray())
            {
                count++;
                var type = Text(element, "type");
                var value = Number(element, "value");
                var seconds = Number(element, "duration");
                hasRandom |= Number(element, "chance", 1) < 1;
                var percent = element.TryGetProperty("percent", out var percentValue)
                    && percentValue.ValueKind == JsonValueKind.True;
                if (type == "Removeallbloodlosses")
                {
                    stops.Add(SupplyStats.LightBleeding);
                    stops.Add(SupplyStats.HeavyBleeding);
                    bleedSeconds = Math.Max(bleedSeconds, seconds);
                    continue;
                }

                var effect = Convert(type, Text(element, "skill"), value, seconds, percent);
                effects.Add(WithDispute(item, effect));
            }
        }

        effects = Merge(effects);
        if (stops.Count > 0)
        {
            var which = stops.Count == 2 ? "light and heavy bleeds" : stops.Contains(SupplyStats.LightBleeding) ? "light bleeds" : "heavy bleeds";
            effects.Add(new StimEffect(
                "bleed", true, $"Stops {which}{ForSeconds(bleedSeconds)}", stops.Count == 2 ? "stops light and heavy bleeds" : $"stops {which}"));
        }

        foreach (var cure in cures)
        {
            var fromCure = cure switch
            {
                SupplyStats.Pain => new StimEffect("pain", true, "Relieves pain", "relieves pain"),
                SupplyStats.Contusion => new StimEffect("contusion", true, "Cures contusion", "cures contusion"),
                "Intoxication" => new StimEffect("radiation", true, "Removes radiation exposure", "removes radiation exposure"),
                SupplyStats.Fracture => new StimEffect("fracture", true, "Fixes fractures", "fixes fractures"),
                SupplyStats.LostLimb => new StimEffect("lostlimb", true, "Heals destroyed limbs", "heals destroyed limbs"),
                SupplyStats.LightBleeding or SupplyStats.HeavyBleeding => null,
                _ => new StimEffect("cure:" + cure, true, null, null)
            };
            if (fromCure is not null && effects.All(effect => effect.Family != fromCure.Family || !effect.Benefit))
            {
                effects.Add(fromCure);
            }
        }

        return new Injector(item, effects, hasRandom, count > 0);
    }

    private static StimEffect WithDispute(QuizItem item, StimEffect effect) =>
        Disputed.Any(pair => pair.Item == item.Name && pair.Family == effect.Family)
            ? effect with { Text = null, Phrase = null }
            : effect;

    /// <summary>One effect per family and direction: the longest one, so a repeated effect is shown once.</summary>
    private static List<StimEffect> Merge(List<StimEffect> effects) =>
        effects
            .GroupBy(effect => (effect.Family, effect.Benefit))
            .Select(group => group.OrderByDescending(effect => effect.Text is not null).First())
            .ToList();

    private static StimEffect Convert(string type, string skill, double value, double seconds, bool percent)
    {
        var duration = ForSeconds(seconds);
        string Signed(double number) => (number > 0 ? "+" : "-") + Math.Abs(number).ToString("0.####", CultureInfo.InvariantCulture);
        StimEffect Rate(string family, string name, string phrase) => new(
            family, value > 0, $"{name} {Signed(value)}/s{duration}", value > 0 ? phrase : null);

        switch (type)
        {
            case "Skill":
                var name = SkillNames.GetValueOrDefault(skill, skill);
                return new StimEffect(
                    "skill:" + skill,
                    value > 0,
                    $"{name} {Signed(value)}{duration}",
                    value > 0 ? $"boosts your {name.ToLowerInvariant()} skill" : null);
            case "MaxStamina":
                return new StimEffect(
                    "maxstamina", value > 0, $"Max stamina {Signed(value)}{duration}", value > 0 ? "increases your maximum stamina" : null);
            case "StaminaRate":
                return Rate("staminarate", "Stamina recovery", "speeds up your stamina recovery");
            case "HealthRate":
                return Rate("healthrate", "Health regeneration", "regenerates your health over time");
            case "EnergyRate":
                return Rate("energyrate", "Energy recovery", "speeds up your energy recovery");
            case "HydrationRate":
                return Rate("hydrationrate", "Hydration recovery", "speeds up your hydration recovery");
            case "WeightLimit" when percent:
                return new StimEffect(
                    "weight",
                    value > 0,
                    $"Weight limit {Signed(Math.Round(value * 100))}%{duration}",
                    value > 0 ? "raises your weight limit" : null);
            case "BodyTemperature":
                return new StimEffect(
                    "temperature",
                    value < 0,
                    $"Body temperature {Signed(value)} °C{duration}",
                    value < 0 ? "lowers your body temperature" : null);
            case "Antidote":
                return new StimEffect(
                    "antidote", true, $"Cures and prevents poisoning{duration}", "cures and prevents poisoning");
            case "HandsTremor":
                return new StimEffect("tremor", false, $"Causes hand tremors{duration}", null);
            case "QuantumTunnelling":
                return new StimEffect("tunnel", false, $"Causes tunnel vision{duration}", null);
            case "Pain":
                return new StimEffect("pain", false, $"Causes pain{duration}", null);
            default:
                // No English text for it (a hidden or technical effect): it counts, but it is never shown.
                return new StimEffect("other:" + type + skill, value >= 0, null, null);
        }
    }

    /// <summary>" for 3 min", " for 40 s"; nothing when the duration is not known.</summary>
    internal static string ForSeconds(double seconds)
    {
        if (seconds <= 0)
        {
            return string.Empty;
        }

        return seconds >= 60 && seconds % 60 == 0
            ? $" for {(seconds / 60).ToString("0", CultureInfo.InvariantCulture)} min"
            : $" for {seconds.ToString("0.##", CultureInfo.InvariantCulture)} s";
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static double Number(JsonElement element, string name, double fallback = 0) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out var number)
            ? number
            : fallback;
}
