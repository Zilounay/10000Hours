using System.Text.Json;

namespace TenThousandHours.Services;

/// <summary>
/// Downloads the Tarkov.dev items feed once per run. Prices and images both read it, so the 17 MB file is fetched
/// and parsed only once. A failed download is not remembered: the next caller tries again.
/// </summary>
public sealed class TarkovFeedSource(IHttpClientFactory httpClientFactory) : IDisposable
{
    private readonly object _gate = new();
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
    /// The English short names (the text printed on an inventory tile) by game item ID. The items feed only holds the
    /// translation key ("{id} ShortName"); the text is in the English file. Small (about 2 MB), so it is not cached.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> GetShortNamesAsync(CancellationToken cancellationToken)
    {
        const string suffix = " ShortName";
        var client = httpClientFactory.CreateClient("tarkov-price-data");
        using var response = await client.GetAsync("regular/items_en", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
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
        lock (_gate)
        {
            task = _items;
            _items = null;
        }

        if (task is { IsCompletedSuccessfully: true })
        {
            task.Result.Document.Dispose();
        }
    }

    private async Task<LoadedFeed> LoadAsync(CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("tarkov-price-data");
        using var response = await client.GetAsync(
            "regular/items", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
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

    private sealed record LoadedFeed(JsonDocument Document, TarkovFeedItems Items);
}
