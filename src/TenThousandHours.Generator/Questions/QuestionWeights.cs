using Microsoft.Extensions.Configuration;

namespace TenThousandHours.Questions;

/// <summary>How often each category comes up per cycle, from <c>Questions:Weights</c> in appsettings.json.</summary>
public sealed class QuestionWeights
{
    public const string ConfigurationSection = "Questions:Weights";

    /// <summary>Every category there is. A weight for another name is refused.</summary>
    public static readonly IReadOnlyList<string> Categories =
    [
        "ammo", "parts", "quests", "armor", "trader-buys", "trader-sells", "slots", "weapons", "caliber",
        "supplies", "ammo-other", "weight", "loot-xp", "parts-other",
        "hideout", "crafts", "barters", "trader-levels", "item-names"
    ];

    /// <summary>Categories that feel alike, so they are kept apart from each other as well.</summary>
    public static readonly IReadOnlyList<IReadOnlyList<string>> Families =
    [
        ["ammo", "ammo-other"],
        ["hideout", "crafts", "barters"],
        ["trader-buys", "trader-sells", "trader-levels"]
    ];

    private readonly Dictionary<string, int> _weights;

    public QuestionWeights(IEnumerable<KeyValuePair<string, int>> weights)
    {
        _weights = new Dictionary<string, int>(weights, StringComparer.Ordinal);
        foreach (var (category, weight) in _weights)
        {
            if (!Categories.Contains(category))
            {
                throw new ArgumentException(
                    $"{ConfigurationSection}: unknown category \"{category}\". Known: {string.Join(", ", Categories)}.");
            }

            if (weight < 0)
            {
                throw new ArgumentException($"{ConfigurationSection}: \"{category}\" has the negative weight {weight}.");
            }
        }

        if (_weights.Values.Sum() == 0)
        {
            throw new ArgumentException($"{ConfigurationSection}: at least one category needs a weight above 0.");
        }
    }

    /// <summary>The weight of a category; 0 (off) when it is not configured.</summary>
    public int this[string category] => _weights.GetValueOrDefault(category);

    public static QuestionWeights FromConfiguration(IConfiguration configuration) =>
        new(configuration.GetSection(ConfigurationSection).Get<Dictionary<string, int>>()
            ?? throw new ArgumentException(
                $"{ConfigurationSection} is missing. Run from the folder that has appsettings.json."));
}
