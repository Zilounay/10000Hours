using System.Text.Json;
using _5000Hours.Configuration;
using Microsoft.Extensions.Options;

namespace _5000Hours.Services;

public sealed record WikiCategoryMember(long PageId, int NamespaceId, string Title);

public sealed record WikiPageContent(
    long PageId,
    int NamespaceId,
    string Title,
    long RevisionId,
    DateTimeOffset RevisionAtUtc,
    string Wikitext);

public sealed class WikiCatalogApiClient(
    IHttpClientFactory httpClientFactory,
    IOptions<WikiSyncOptions> options)
{
    private const int FileTitleBatchSize = 50;

    public async Task<IReadOnlyList<WikiCategoryMember>> GetCategoryMembersAsync(
        string categoryTitle,
        CancellationToken cancellationToken)
    {
        var members = new List<WikiCategoryMember>();
        string? memberContinue = null;
        string? continueToken = null;
        var seenTokens = new HashSet<string>(StringComparer.Ordinal);

        do
        {
            var query = new Dictionary<string, string>
            {
                ["action"] = "query",
                ["list"] = "categorymembers",
                ["cmtitle"] = categoryTitle.StartsWith("Category:", StringComparison.OrdinalIgnoreCase)
                    ? categoryTitle
                    : $"Category:{categoryTitle}",
                ["cmtype"] = "page|subcat",
                ["cmnamespace"] = "0|14",
                ["cmlimit"] = "500",
                ["format"] = "json"
            };

            if (memberContinue is not null)
            {
                query["cmcontinue"] = memberContinue;
                query["continue"] = continueToken ?? "-||";
            }

            using var document = await GetJsonAsync(query, cancellationToken);
            ThrowOnApiError(document.RootElement);

            if (document.RootElement.TryGetProperty("query", out var queryElement)
                && queryElement.TryGetProperty("categorymembers", out var memberList))
            {
                foreach (var member in memberList.EnumerateArray())
                {
                    if (member.TryGetProperty("pageid", out var pageIdElement)
                        && member.TryGetProperty("ns", out var namespaceElement)
                        && member.TryGetProperty("title", out var titleElement)
                        && pageIdElement.TryGetInt64(out var pageId)
                        && namespaceElement.TryGetInt32(out var namespaceId)
                        && titleElement.GetString() is { } title)
                    {
                        members.Add(new WikiCategoryMember(pageId, namespaceId, title));
                    }
                }
            }

            memberContinue = null;
            continueToken = null;
            if (document.RootElement.TryGetProperty("continue", out var continuation))
            {
                if (continuation.TryGetProperty("cmcontinue", out var memberContinueElement))
                {
                    memberContinue = memberContinueElement.GetString();
                }

                if (continuation.TryGetProperty("continue", out var continueElement))
                {
                    continueToken = continueElement.GetString();
                }
            }

            if (memberContinue is not null
                && !seenTokens.Add($"{memberContinue}|{continueToken}"))
            {
                throw new JsonException($"The wiki repeated a category continuation token for {categoryTitle}.");
            }
        }
        while (memberContinue is not null);

        return members;
    }

    public async Task<IReadOnlyList<WikiPageContent>> GetPageContentsAsync(
        IReadOnlyCollection<long> pageIds,
        CancellationToken cancellationToken)
    {
        if (pageIds.Count == 0)
        {
            return [];
        }

        var query = new Dictionary<string, string>
        {
            ["action"] = "query",
            ["prop"] = "revisions",
            ["rvprop"] = "ids|timestamp|content",
            ["rvslots"] = "main",
            ["pageids"] = string.Join("|", pageIds),
            ["format"] = "json"
        };

        using var document = await GetJsonAsync(query, cancellationToken);
        ThrowOnApiError(document.RootElement);

        var pages = new List<WikiPageContent>();
        if (!document.RootElement.TryGetProperty("query", out var queryElement)
            || !queryElement.TryGetProperty("pages", out var pageList))
        {
            throw new JsonException("The wiki page response did not contain a pages collection.");
        }

        foreach (var page in pageList.EnumerateObject())
        {
            var value = page.Value;
            if (!value.TryGetProperty("pageid", out var pageIdElement)
                || !pageIdElement.TryGetInt64(out var pageId)
                || !value.TryGetProperty("ns", out var namespaceElement)
                || !namespaceElement.TryGetInt32(out var namespaceId)
                || !value.TryGetProperty("title", out var titleElement)
                || titleElement.GetString() is not { } title
                || !value.TryGetProperty("revisions", out var revisions)
                || revisions.GetArrayLength() == 0)
            {
                continue;
            }

            var revision = revisions[0];
            if (!revision.TryGetProperty("revid", out var revisionIdElement)
                || !revisionIdElement.TryGetInt64(out var revisionId)
                || !revision.TryGetProperty("timestamp", out var timestampElement)
                || !DateTimeOffset.TryParse(timestampElement.GetString(), out var revisionAtUtc)
                || !revision.TryGetProperty("slots", out var slots)
                || !slots.TryGetProperty("main", out var mainSlot)
                || !TryGetContent(mainSlot, out var wikitext))
            {
                continue;
            }

            pages.Add(new WikiPageContent(
                pageId,
                namespaceId,
                title,
                revisionId,
                revisionAtUtc,
                wikitext));
        }

        return pages;
    }

    public async Task<IReadOnlyDictionary<string, string>> GetFileImageUrlsAsync(
        IEnumerable<string> fileNames,
        CancellationToken cancellationToken)
    {
        var titles = fileNames
            .Select(fileName => fileName.StartsWith("File:", StringComparison.OrdinalIgnoreCase)
                ? fileName
                : $"File:{fileName}")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (titles.Length == 0)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        var imageUrls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var titleBatch in titles.Chunk(FileTitleBatchSize))
        {
            var query = new Dictionary<string, string>
            {
                ["action"] = "query",
                ["prop"] = "imageinfo",
                ["iiprop"] = "url",
                ["iiurlwidth"] = "320",
                ["redirects"] = "1",
                ["titles"] = string.Join("|", titleBatch),
                ["format"] = "json"
            };

            using var document = await GetJsonAsync(query, cancellationToken);
            ThrowOnApiError(document.RootElement);

            if (!document.RootElement.TryGetProperty("query", out var queryElement)
                || !queryElement.TryGetProperty("pages", out var pageList))
            {
                throw new JsonException("The wiki image response did not contain a pages collection.");
            }

            foreach (var page in pageList.EnumerateObject())
            {
                var value = page.Value;
                if (!value.TryGetProperty("title", out var titleElement)
                    || titleElement.GetString() is not { } title
                    || !value.TryGetProperty("imageinfo", out var imageInfo)
                    || imageInfo.GetArrayLength() == 0)
                {
                    continue;
                }

                var image = imageInfo[0];
                var imageUrl = image.TryGetProperty("thumburl", out var thumbnailUrl)
                    ? thumbnailUrl.GetString()
                    : null;
                imageUrl ??= image.TryGetProperty("url", out var originalUrl)
                    ? originalUrl.GetString()
                    : null;
                if (imageUrl is not null
                    && Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri)
                    && uri.Scheme is "http" or "https")
                {
                    imageUrls[NormalizeFileTitle(title)] = uri.AbsoluteUri;
                }
            }
        }

        return imageUrls;
    }

    private async Task<JsonDocument> GetJsonAsync(
        IReadOnlyDictionary<string, string> query,
        CancellationToken cancellationToken)
    {
        var queryString = string.Join(
            "&",
            query.Select(parameter =>
                $"{Uri.EscapeDataString(parameter.Key)}={Uri.EscapeDataString(parameter.Value)}"));
        var requestUri = new UriBuilder(options.Value.ApiUrl) { Query = queryString }.Uri;

        using var response = await httpClientFactory
            .CreateClient("tarkov-wiki")
            .GetAsync(requestUri, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private static bool TryGetContent(JsonElement slot, out string content)
    {
        if (slot.TryGetProperty("*", out var legacyContent)
            && legacyContent.GetString() is { } legacyText)
        {
            content = legacyText;
            return true;
        }

        if (slot.TryGetProperty("content", out var currentContent)
            && currentContent.GetString() is { } currentText)
        {
            content = currentText;
            return true;
        }

        content = string.Empty;
        return false;
    }

    private static void ThrowOnApiError(JsonElement root)
    {
        if (root.TryGetProperty("error", out var error))
        {
            var code = error.TryGetProperty("code", out var codeElement) ? codeElement.GetString() : "unknown";
            var info = error.TryGetProperty("info", out var infoElement) ? infoElement.GetString() : "no details";
            throw new JsonException($"The wiki API returned {code}: {info}");
        }
    }

    private static string NormalizeFileTitle(string title)
    {
        var normalized = title.StartsWith("File:", StringComparison.OrdinalIgnoreCase)
            ? title["File:".Length..]
            : title;
        return normalized.Replace('_', ' ').Trim();
    }
}
