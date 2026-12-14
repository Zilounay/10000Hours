using System.Text.RegularExpressions;

namespace TenThousandHours.Services;

/// <summary>Why the importer did not take a page. Stored in <c>WikiSkippedPage.Reason</c>.</summary>
public static class SkipReasons
{
    /// <summary>An item page without an infobox: nothing to read.</summary>
    public const string NoInfobox = "no-infobox";

    /// <summary>A page in an item category whose infobox is a quest infobox.</summary>
    public const string QuestInfobox = "quest-infobox";

    /// <summary>A page in a quest category that has no quest infobox, "Objectives" or "Rewards" section.</summary>
    public const string NotQuestPage = "not-quest-page";

    /// <summary>An item page for a key or keycard (T18): valid, but never used in questions.</summary>
    public const string Key = "key";

    /// <summary>An item page for a map (T18): valid, but never used in questions.</summary>
    public const string Map = "map";

    /// <summary>
    /// Reasons that depend only on the title and the infobox template. They are judged again on the stored catalog
    /// items at every sync, so a changed rule applies without downloading the pages (see
    /// <see cref="PageSkipRules.EvaluateStoredItem"/>).
    /// </summary>
    public static bool IsLocal(string reason) => reason is Key or Map;
}

/// <summary>
/// The one place that decides whether a wiki page is left out of the catalog. A skipped page is recorded in
/// <c>WikiSkippedPages</c> and is not offered again until its wiki revision or title changes.
///
/// To add a rule (T18: keys and maps, which are skipped on purpose even though they are valid items), add a reason to
/// <see cref="SkipReasons"/>, return it from <see cref="Evaluate"/>, and increase <see cref="Version"/>. On the next
/// sync every record made under an older version is offered again, judged by the new rules and either renewed or
/// removed. A skipped page that already has a catalog item is made inactive and stays inactive.
/// </summary>
public static partial class PageSkipRules
{
    public const int Version = 2;

    /// <summary>The infobox template of key and keycard pages. Every page that uses it is a key.</summary>
    public const string KeyTemplate = "Infobox key";

    /// <summary>The infobox templates whose item pages are always skipped. Put new templates here.</summary>
    public static readonly string[] ExcludedTemplates = [KeyTemplate];

    /// <summary>
    /// Item types (the infobox <c>type</c>) that are never the subject or an answer of a question (T25), besides the
    /// loot containers (<see cref="LootContainerSuffix"/>). Compared as a whole, case-insensitive.
    /// <para>
    /// Unlike keys and maps these pages are not skipped: they stay in the catalog, and <c>QuestionCatalog</c> leaves
    /// them out when it loads. The type is a stored stat that a wiki edit can change, so the filter always follows the
    /// stored value: a change of this list or of a page needs no new <see cref="Version"/>, no download of 600 pages and
    /// no skip record, and it works on a database made by older code. Every question source reads that one catalog, so
    /// no source can forget the rule.
    /// </para>
    /// </summary>
    public static readonly string[] NeverUsedTypes =
    [
        "Quest item",
        "Note",
        "Audio tape",
        "Poster",
        "Weapon camouflage",
        "Armband",
        "Vanity helmet mod",
        "Extraction intel",
        "BattlePass documents"
    ];

    /// <summary>
    /// All loot containers end like this: "Loot Container", "Reward Loot Container", "Event Reward Loot Container",
    /// "Pickupable Loot Container"... The type "Container" (item cases) and "Secure container" do not, and are used.
    /// </summary>
    private const string LootContainerSuffix = "loot container";

    /// <summary>Whether items of this type never appear in a question.</summary>
    public static bool IsNeverUsedType(string type) =>
        NeverUsedTypes.Contains(type.Trim(), StringComparer.OrdinalIgnoreCase)
        || type.Trim().EndsWith(LootContainerSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Pages named like a key or map that are something else. Compared with the whole title, case-insensitive.</summary>
    public static readonly string[] NameExceptions =
    [
        "Key tool",
        "Key case",
        "Keycard holder case",
        "RFID keycard encryption device"
    ];

    [GeneratedRegex(@"\b(keys?|keycards?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyWord();

    [GeneratedRegex(@"\bmaps?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MapWord();

    /// <summary>The reason to skip the page, or null when it is usable.</summary>
    public static string? Evaluate(string title, string entityKind, string wikitext, ParsedInfobox? infobox)
    {
        if (entityKind == "quest")
        {
            return IsQuestPage(wikitext, infobox) ? null : SkipReasons.NotQuestPage;
        }

        if (infobox is null)
        {
            return SkipReasons.NoInfobox;
        }

        return infobox.TemplateName.Contains("quest", StringComparison.OrdinalIgnoreCase)
            ? SkipReasons.QuestInfobox
            : EvaluateItemIdentity(title, infobox.TemplateName);
    }

    /// <summary>
    /// Judges an item that is already in the catalog without its page: only the title is stored, plus whether the page
    /// uses an excluded infobox (the sync asks the wiki which pages do, in one listing). Returns a reason for which
    /// <see cref="SkipReasons.IsLocal"/> is true, or null.
    /// </summary>
    public static string? EvaluateStoredItem(string title, bool usesExcludedTemplate) =>
        EvaluateItemIdentity(title, usesExcludedTemplate ? KeyTemplate : null);

    /// <summary>The key and map rules, shared by the importer (which has the infobox) and the stored-item check.</summary>
    private static string? EvaluateItemIdentity(string title, string? infoboxTemplate)
    {
        if (NameExceptions.Contains(title.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        if (infoboxTemplate is not null
            && ExcludedTemplates.Contains(infoboxTemplate.Replace('_', ' ').Trim(), StringComparer.OrdinalIgnoreCase))
        {
            return SkipReasons.Key;
        }

        if (KeyWord().IsMatch(title))
        {
            return SkipReasons.Key;
        }

        return MapWord().IsMatch(title) ? SkipReasons.Map : null;
    }

    private static bool IsQuestPage(string wikitext, ParsedInfobox? infobox) =>
        infobox?.TemplateName.Contains("quest", StringComparison.OrdinalIgnoreCase) == true
        || wikitext.Contains("==Objectives==", StringComparison.OrdinalIgnoreCase)
        || wikitext.Contains("==Rewards==", StringComparison.OrdinalIgnoreCase);
}
