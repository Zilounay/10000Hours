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
public static class PageSkipRules
{
    public const int Version = 1;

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
            : null;
    }

    private static bool IsQuestPage(string wikitext, ParsedInfobox? infobox) =>
        infobox?.TemplateName.Contains("quest", StringComparison.OrdinalIgnoreCase) == true
        || wikitext.Contains("==Objectives==", StringComparison.OrdinalIgnoreCase)
        || wikitext.Contains("==Rewards==", StringComparison.OrdinalIgnoreCase);
}
