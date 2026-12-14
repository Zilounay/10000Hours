using System.Text.Json;

namespace TenThousandHours.Services;

/// <summary>One entry of the Tarkov.dev <c>regular/items</c> feed.</summary>
/// <param name="Id">The game item ID (the key in the feed).</param>
/// <param name="WikiTitle">The wiki page title from <c>wikiLink</c> (URL-decoded, underscores to spaces), or null.</param>
/// <param name="IsPreset">Weapon presets are separate entries that share the base weapon's wiki page. They are never matched.</param>
/// <param name="GridImageUrl">The inventory tile.</param>
/// <param name="DefaultPresetId">For weapons: the preset that shows the weapon with its default parts.</param>
/// <param name="Json">The whole entry, for prices and other fields. Valid while the feed's document is alive.</param>
public sealed record FeedItem(
    string Id,
    string? WikiTitle,
    bool IsPreset,
    string? GridImageUrl,
    string? DefaultPresetId,
    JsonElement Json);

/// <summary>The parsed items of the Tarkov.dev feed.</summary>
public sealed class TarkovFeedItems
{
    private readonly Dictionary<string, FeedItem> _byId = new(StringComparer.OrdinalIgnoreCase);

    public static TarkovFeedItems Parse(JsonElement itemsObject)
    {
        var feed = new TarkovFeedItems();
        foreach (var property in itemsObject.EnumerateObject())
        {
            var json = property.Value;
            if (json.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            feed._byId[property.Name] = new FeedItem(
                property.Name,
                WikiTitleFromLink(ReadString(json, "wikiLink")),
                IsPresetEntry(json),
                ReadString(json, "gridImageLink"),
                json.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
                    ? ReadString(properties, "defaultPreset")
                    : null,
                json);
        }

        return feed;
    }

    public int Count => _byId.Count;

    public IEnumerable<FeedItem> Items => _byId.Values;

    public FeedItem? Get(string? id) => id is not null && _byId.TryGetValue(id, out var item) ? item : null;

    /// <summary>The page title in a wiki link: URL-decoded, underscores to spaces, without a #section.</summary>
    public static string? WikiTitleFromLink(string? wikiLink)
    {
        const string marker = "/wiki/";
        if (string.IsNullOrWhiteSpace(wikiLink))
        {
            return null;
        }

        var start = wikiLink.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        var title = wikiLink[(start + marker.Length)..];
        var hash = title.IndexOf('#');
        if (hash >= 0)
        {
            title = title[..hash];
        }

        try
        {
            title = Uri.UnescapeDataString(title);
        }
        catch (UriFormatException)
        {
            return null;
        }

        title = title.Replace('_', ' ').Trim();
        return title.Length == 0 ? null : title;
    }

    private static bool IsPresetEntry(JsonElement json) =>
        json.TryGetProperty("types", out var types)
        && types.ValueKind == JsonValueKind.Array
        && types.EnumerateArray().Any(type => type.ValueKind == JsonValueKind.String && type.GetString() == "preset");

    private static string? ReadString(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>What the matcher needs to know about a catalog item.</summary>
/// <param name="GameItemId">The wiki infobox <c>node</c>. Pages that cover several variants list several IDs, separated by spaces.</param>
/// <param name="Title">The wiki page title.</param>
public readonly record struct CatalogItemRef(long PageId, string? GameItemId, string Title, bool IsActive);

public enum FeedMatchKind
{
    GameItemId,
    PageTitle
}

/// <summary>
/// Matches catalog items to Tarkov.dev feed items. Used for prices and images (and by later tickets that need the
/// feed item of a catalog item). The match is one to one:
/// <list type="number">
/// <item>A game item ID (any of the IDs on the page, in order) beats a page title.</item>
/// <item>The title match needs exactly one feed item with that title, otherwise it is skipped as ambiguous.</item>
/// <item>Weapon presets are never matched: they share the weapon's wiki page, and prices belong to the base item.</item>
/// <item>If several catalog items want the same feed item, one wins: first the one whose title is also the feed's
/// title, then an active item, then the lowest page ID. The others get no match and are counted in
/// <see cref="LostToAnotherItem"/>.</item>
/// </list>
/// </summary>
public sealed class FeedItemMatcher
{
    private readonly Dictionary<long, (FeedItem Item, FeedMatchKind Kind)> _byPage = [];
    private readonly Dictionary<string, long> _byFeedId = new(StringComparer.OrdinalIgnoreCase);

    private FeedItemMatcher()
    {
    }

    /// <summary>Catalog items that had a feed candidate but lost it to another catalog item.</summary>
    public int LostToAnotherItem { get; private set; }

    /// <summary>Catalog items whose title matched several feed items, so no title match was made.</summary>
    public int AmbiguousTitles { get; private set; }

    public int MatchedCount => _byPage.Count;

    public static FeedItemMatcher Create(TarkovFeedItems feed, IEnumerable<CatalogItemRef> catalogItems)
    {
        var matcher = new FeedItemMatcher();
        var feedIdsByTitle = new Dictionary<string, List<FeedItem>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in feed.Items.Where(item => !item.IsPreset && item.WikiTitle is not null))
        {
            if (!feedIdsByTitle.TryGetValue(item.WikiTitle!, out var list))
            {
                feedIdsByTitle[item.WikiTitle!] = list = [];
            }

            list.Add(item);
        }

        var candidates = new List<Candidate>();
        var withCandidate = new HashSet<long>();
        foreach (var catalogItem in catalogItems)
        {
            var ids = (catalogItem.GameItemId ?? string.Empty)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var index = 0; index < ids.Length; index++)
            {
                if (feed.Get(ids[index]) is { IsPreset: false } byId)
                {
                    candidates.Add(new Candidate(catalogItem, byId, FeedMatchKind.GameItemId, index));
                    withCandidate.Add(catalogItem.PageId);
                }
            }

            if (feedIdsByTitle.TryGetValue(catalogItem.Title.Trim(), out var byTitle))
            {
                if (byTitle.Count == 1)
                {
                    candidates.Add(new Candidate(catalogItem, byTitle[0], FeedMatchKind.PageTitle, 0));
                    withCandidate.Add(catalogItem.PageId);
                }
                else if (!ids.Any(id => feed.Get(id) is { IsPreset: false }))
                {
                    matcher.AmbiguousTitles++;
                }
            }
        }

        // Strongest first; the first free pair wins, so the result does not depend on the input order.
        var ordered = candidates
            .OrderBy(candidate => candidate.Kind)
            .ThenBy(candidate => TitlesAgree(candidate) ? 0 : 1)
            .ThenBy(candidate => candidate.Item.IsActive ? 0 : 1)
            .ThenBy(candidate => candidate.IdIndex)
            .ThenBy(candidate => candidate.Item.PageId);
        foreach (var candidate in ordered)
        {
            if (matcher._byPage.ContainsKey(candidate.Item.PageId)
                || matcher._byFeedId.ContainsKey(candidate.Feed.Id))
            {
                continue;
            }

            matcher._byPage[candidate.Item.PageId] = (candidate.Feed, candidate.Kind);
            matcher._byFeedId[candidate.Feed.Id] = candidate.Item.PageId;
        }

        matcher.LostToAnotherItem = withCandidate.Count(pageId => !matcher._byPage.ContainsKey(pageId));
        return matcher;
    }

    /// <summary>The feed item of a catalog item, or null.</summary>
    public FeedItem? FeedItemFor(long pageId) =>
        _byPage.TryGetValue(pageId, out var match) ? match.Item : null;

    public FeedMatchKind? KindFor(long pageId) =>
        _byPage.TryGetValue(pageId, out var match) ? match.Kind : null;

    /// <summary>The catalog item of a feed item, or null.</summary>
    public long? PageIdFor(string feedItemId) =>
        _byFeedId.TryGetValue(feedItemId, out var pageId) ? pageId : null;

    private static bool TitlesAgree(Candidate candidate) =>
        string.Equals(candidate.Item.Title.Trim(), candidate.Feed.WikiTitle, StringComparison.OrdinalIgnoreCase);

    private sealed record Candidate(CatalogItemRef Item, FeedItem Feed, FeedMatchKind Kind, int IdIndex);
}
