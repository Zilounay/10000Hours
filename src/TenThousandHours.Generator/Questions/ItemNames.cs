using System.Text.RegularExpressions;

namespace TenThousandHours.Questions;

/// <summary>The item name shown above the picture.</summary>
internal static partial class ItemNames
{
    /// <summary>
    /// Uses the wiki short name when there is one; otherwise the full name with only the exact answer value removed
    /// (as a whole word). Never returns a placeholder.
    /// </summary>
    public static string GetDisplayName(string name, string? shortName, string? answerValue)
    {
        if (!string.IsNullOrWhiteSpace(shortName))
        {
            return CollapseSpaces(shortName);
        }

        var fullName = CollapseSpaces(name);
        if (string.IsNullOrWhiteSpace(answerValue))
        {
            return fullName;
        }

        var stripped = Regex.Replace(
            fullName,
            $@"(?<!\S){Regex.Escape(answerValue.Trim())}(?!\S)",
            " ",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        stripped = CollapseSpaces(stripped).Trim(' ', '-', ',', ':', ';');
        return stripped.Length == 0 ? fullName : stripped;
    }

    public static string CollapseSpaces(string value) => WhitespaceRegex().Replace(value, " ").Trim();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
