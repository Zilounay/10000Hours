using System.Text.Json;

namespace TenThousandHours.Services;

/// <summary>
/// Downloads the Tarkov.dev feeds once per run. Prices, images and popularity all read the items, so the 17 MB file is
/// fetched and parsed only once. A failed download is not remembered: the next caller tries again.
/// </summary>
public sealed class TarkovFeedSource(IHttpClientFactory httpClientFactory) : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Task<JsonDocument>> _documents = new(StringComparer.Ordinal);
    private Task<LoadedFeed>? _items;

    public async Task<TarkovFeedItems> GetItemsAsync(CancellationToken cancellationToken)
    {
        Task<LoadedFeed> task;
        lock (_gate)
        {
            if (_items is null || _items.IsFaulted || _items.IsCanceled)
            {
                _items = LoadAsync(cancellationToken);
            }

            task = _items;
        }

        return (await task).Items;
    }

    /// <summary>
    /// Another file of the feed (<c>regular/tasks</c>, <c>regular/barters</c>...), downloaded once per run like the items.
    /// Do not dispose it: it belongs to this class.
    /// </summary>
    public Task<JsonDocument> GetDocumentAsync(string endpoint, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_documents.TryGetValue(endpoint, out var task) || task.IsFaulted || task.IsCanceled)
            {
                _documents[endpoint] = task = DownloadAsync(endpoint, cancellationToken);
            }

            return task;
        }
    }

    /// <summary>
    /// The English short names (the text printed on an inventory tile) by game item ID. The items feed only holds the
    /// translation key ("{id} ShortName"); the text is in the English file. Small (about 2 MB), so it is not cached.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> GetShortNamesAsync(CancellationToken cancellationToken)
    {
        const string suffix = " ShortName";
        using var document = await DownloadAsync("regular/items_en", cancellationToken);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in data.EnumerateObject())
            {
                if (property.Name.EndsWith(suffix, StringComparison.Ordinal)
                    && property.Value.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(property.Value.GetString()))
                {
                    names[property.Name[..^suffix.Length]] = property.Value.GetString()!.Trim();
                }
            }
        }

        return names;
    }

    public void Dispose()
    {
        Task<LoadedFeed>? task;
        Task<JsonDocument>[] documents;
        lock (_gate)
        {
            task = _items;
            _items = null;
            documents = [.. _documents.Values];
            _documents.Clear();
        }

        foreach (var document in documents.Where(document => document.IsCompletedSuccessfully))
        {
            document.Result.Dispose();
        }

        if (task is { IsCompletedSuccessfully: true })
        {
            task.Result.Document.Dispose();
        }
    }

    private async Task<LoadedFeed> LoadAsync(CancellationToken cancellationToken)
    {
        var document = await DownloadAsync("regular/items", cancellationToken);
        try
        {
            if (!document.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("items", out var items)
                || items.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("The Tarkov price source response is missing the data.items object.");
            }

            return new LoadedFeed(document, TarkovFeedItems.Parse(items));
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private async Task<JsonDocument> DownloadAsync(string endpoint, CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("tarkov-price-data");
        using var response = await client.GetAsync(
            endpoint, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private sealed record LoadedFeed(JsonDocument Document, TarkovFeedItems Items);
}
