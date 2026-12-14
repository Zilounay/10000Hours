using System.Text.Json;
using TenThousandHours.Configuration;
using Microsoft.Extensions.Options;

namespace TenThousandHours.Services;

public sealed record WikiCategoryMember(long PageId, int NamespaceId, string Title);

public sealed record WikiPageContent(
    long PageId,
    int NamespaceId,
    string Title,
    long RevisionId,
    DateTimeOffset RevisionAtUtc,
    string Wikitext);

/// <summary>Where a wiki file can be downloaded. <c>Url</c> is already a 256-pixel thumbnail when the file is wider.</summary>
public sealed record WikiFileUrl(string FileName, string Url);

public sealed class WikiCatalogApiClient(
    IHttpClientFactory httpClientFactory,
    IOptions<WikiSyncOptions> options)
{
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

    /// <summary>
    /// The IDs of the article pages that use a template (one cheap listing request per 500 pages, no page content). The
    /// sync uses it to learn which stored items have a given infobox without downloading them again.
    /// </summary>
    public async Task<IReadOnlySet<long>> GetPageIdsUsingTemplateAsync(
        string templateTitle,
        CancellationToken cancellationToken)
    {
        var ids = new HashSet<long>();
        string? embeddedContinue = null;
        string? continueToken = null;
        var seenTokens = new HashSet<string>(StringComparer.Ordinal);

        do
        {
            var query = new Dictionary<string, string>
            {
                ["action"] = "query",
                ["list"] = "embeddedin",
                ["eititle"] = templateTitle.StartsWith("Template:", StringComparison.OrdinalIgnoreCase)
                    ? templateTitle
                    : $"Template:{templateTitle}",
                ["einamespace"] = "0",
                ["eilimit"] = "500",
                ["format"] = "json"
            };

            if (embeddedContinue is not null)
            {
                query["eicontinue"] = embeddedContinue;
                query["continue"] = continueToken ?? "-||";
            }

            using var document = await GetJsonAsync(query, cancellationToken);
            ThrowOnApiError(document.RootElement);

            if (document.RootElement.TryGetProperty("query", out var queryElement)
                && queryElement.TryGetProperty("embeddedin", out var pageList))
            {
                foreach (var page in pageList.EnumerateArray())
                {
                    if (page.TryGetProperty("pageid", out var pageIdElement) && pageIdElement.TryGetInt64(out var pageId))
                    {
                        ids.Add(pageId);
                    }
                }
            }

            embeddedContinue = null;
            continueToken = null;
            if (document.RootElement.TryGetProperty("continue", out var continuation))
            {
                if (continuation.TryGetProperty("eicontinue", out var embeddedElement))
                {
                    embeddedContinue = embeddedElement.GetString();
                }

                if (continuation.TryGetProperty("continue", out var continueElement))
                {
                    continueToken = continueElement.GetString();
                }
            }

            if (embeddedContinue is not null
                && !seenTokens.Add($"{embeddedContinue}|{continueToken}"))
            {
                throw new JsonException($"The wiki repeated a continuation token for the users of {templateTitle}.");
            }
        }
        while (embeddedContinue is not null);

        return ids;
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

    /// <summary>
    /// Resolves wiki file names (like "Glock17 icon.png") to download URLs with one imageinfo request per up to 50
    /// files. Files wider than 256 pixels come as a 256-pixel thumbnail. Files the wiki does not have are missing from
    /// the result.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, WikiFileUrl>> GetFileUrlsAsync(
        IReadOnlyCollection<string> fileNames,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, WikiFileUrl>(StringComparer.OrdinalIgnoreCase);
        var names = fileNames
            .Select(name => name.Replace('_', ' ').Trim())
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (var batch in names.Chunk(50))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var query = new Dictionary<string, string>
            {
                ["action"] = "query",
                ["prop"] = "imageinfo",
                ["iiprop"] = "url|size",
                ["iiurlwidth"] = "256",
                ["titles"] = string.Join("|", batch.Select(name => $"File:{name}")),
                ["redirects"] = "1",
                ["format"] = "json"
            };

            using var document = await GetJsonAsync(query, cancellationToken);
            ThrowOnApiError(document.RootElement);
            if (!document.RootElement.TryGetProperty("query", out var queryElement))
            {
                continue;
            }

            // "File:A_b.png" is normalized to "File:A b.png", and a redirect points to another title. Map every
            // title in the answer back to the name that was asked for.
            var asked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in batch)
            {
                asked[$"File:{name}"] = name;
            }

            foreach (var listName in new[] { "normalized", "redirects" })
            {
                if (!queryElement.TryGetProperty(listName, out var mappings)
                    || mappings.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var mapping in mappings.EnumerateArray())
                {
                    if (mapping.TryGetProperty("from", out var from)
                        && mapping.TryGetProperty("to", out var to)
                        && from.GetString() is { } fromTitle
                        && to.GetString() is { } toTitle
                        && asked.TryGetValue(fromTitle, out var original))
                    {
                        asked[toTitle] = original;
                    }
                }
            }

            if (!queryElement.TryGetProperty("pages", out var pages))
            {
                continue;
            }

            foreach (var page in pages.EnumerateObject())
            {
                var value = page.Value;
                if (!value.TryGetProperty("title", out var titleElement)
                    || titleElement.GetString() is not { } title
                    || !asked.TryGetValue(title, out var name)
                    || !value.TryGetProperty("imageinfo", out var infos)
                    || infos.ValueKind != JsonValueKind.Array
                    || infos.GetArrayLength() == 0)
                {
                    continue;
                }

                var info = infos[0];
                var url = info.TryGetProperty("url", out var urlElement) ? urlElement.GetString() : null;
                if (info.TryGetProperty("thumburl", out var thumbElement)
                    && thumbElement.GetString() is { Length: > 0 } thumbUrl
                    && info.TryGetProperty("width", out var widthElement)
                    && widthElement.TryGetInt32(out var width)
                    && width > 256)
                {
                    url = thumbUrl;
                }

                if (!string.IsNullOrWhiteSpace(url))
                {
                    result[name] = new WikiFileUrl(name, url);
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
        }

        return result;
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
}
