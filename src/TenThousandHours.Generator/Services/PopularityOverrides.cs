using System.Text.Json;
using System.Text.RegularExpressions;
using TenThousandHours.Data;
using TenThousandHours.Questions;

namespace TenThousandHours.Services;

/// <summary>
/// <c>popularity-overrides.json</c>: tiers corrected by hand. They always win over the score.
/// <code>
/// {
///   "items": { "Colt M4A1 5.56x45 assault rifle": "known" },
///   "patterns": { "* Flash Bang grenade": "familiar" }
/// }
/// </code>
/// An item is the exact name (the wiki page title), and also counts for its colour variants. In a pattern, * stands
/// for any text. Upper and lower case do not matter. The exact name goes first, then a colour variant's name, then
/// the first pattern that matches.
/// </summary>
public sealed class PopularityOverrides
{
    public const string FileName = "popularity-overrides.json";

    public static readonly PopularityOverrides None = new([], []);

    private readonly Dictionary<string, PopularityTier> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PopularityTier> _variants = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Text, Regex Regex, PopularityTier Tier)> _patterns = [];

    private PopularityOverrides(
        IEnumerable<KeyValuePair<string, PopularityTier>> items,
        IEnumerable<KeyValuePair<string, PopularityTier>> patterns)
    {
        foreach (var (name, tier) in items)
        {
            _items[name.Trim()] = tier;
            _variants.TryAdd(ItemVariants.GetVariantKey(name), tier);
        }

        foreach (var (pattern, tier) in patterns)
        {
            var regex = "^" + Regex.Escape(pattern.Trim()).Replace(@"\*", ".*", StringComparison.Ordinal) + "$";
            _patterns.Add((pattern, new Regex(regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), tier));
        }
    }

    public PopularityTier? For(string name)
    {
        if (_items.TryGetValue(name.Trim(), out var tier)
            || _variants.TryGetValue(ItemVariants.GetVariantKey(name), out tier))
        {
            return tier;
        }

        foreach (var pattern in _patterns)
        {
            if (pattern.Regex.IsMatch(name.Trim()))
            {
                return pattern.Tier;
            }
        }

        return null;
    }

    /// <summary>The entries that match none of these names, such as an item the wiki has renamed.</summary>
    public IReadOnlyList<string> FindUnused(IReadOnlyCollection<string> names)
    {
        var known = names.Select(name => name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return
        [
            .. _items.Keys.Where(name => !known.Contains(name)),
            .. _patterns.Where(pattern => !known.Any(pattern.Regex.IsMatch)).Select(pattern => pattern.Text)
        ];
    }

    public static PopularityOverrides Load(string path)
    {
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"{path}: {exception.Message}", exception);
        }
    }

    public static PopularityOverrides Parse(string json)
    {
        using var document = JsonDocument.Parse(
            json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Expected an object with \"items\" and \"patterns\".");
        }

        var sections = new Dictionary<string, List<KeyValuePair<string, PopularityTier>>>(StringComparer.Ordinal)
        {
            ["items"] = [],
            ["patterns"] = []
        };
        foreach (var section in document.RootElement.EnumerateObject())
        {
            if (!sections.TryGetValue(section.Name, out var entries) || section.Value.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(
                    $"Unexpected \"{section.Name}\": use the objects \"items\" and \"patterns\".");
            }

            foreach (var entry in section.Value.EnumerateObject())
            {
                var text = entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString() : entry.Value.GetRawText();
                entries.Add(new(entry.Name, text?.ToLowerInvariant() switch
                {
                    "known" => PopularityTier.Known,
                    "familiar" => PopularityTier.Familiar,
                    "obscure" => PopularityTier.Obscure,
                    _ => throw new InvalidDataException(
                        $"Unknown tier \"{text}\" for \"{entry.Name}\": use known, familiar or obscure.")
                }));
            }
        }

        return new PopularityOverrides(sections["items"], sections["patterns"]);
    }
}
