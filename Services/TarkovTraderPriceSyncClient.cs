using System.Text.Json;
using _5000Hours.Data;
using Microsoft.EntityFrameworkCore;

namespace _5000Hours.Services;

public sealed class TarkovTraderPriceSyncClient(
    IHttpClientFactory httpClientFactory,
    IDbContextFactory<CatalogDbContext> dbContextFactory,
    QuizQuestionGenerator questionGenerator,
    ILogger<TarkovTraderPriceSyncClient> logger,
    IConfiguration configuration,
    IWebHostEnvironment environment)
{
    private const long MaximumImageBytes = 10 * 1024 * 1024;
    private const string ItemsEndpoint = "regular/items";
    private const string TradersEndpoint = "regular/traders_en";
    private const string PriceSourceUrl = "https://json.tarkov.dev/regular/items";
    private const string TraderSellPriceStatKey = "vendor_price";
    private const string TraderBuyPriceStatKey = "trader_buy_price";
    private readonly string _imageDirectory = Path.GetFullPath(
        configuration["Catalog:ImageDirectory"] ?? Path.Combine("App_Data", "images"),
        environment.ContentRootPath);

    public async Task SyncPricesAsync(CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("tarkov-price-data");
        var itemsTask = GetJsonAsync(client, ItemsEndpoint, cancellationToken);
        var tradersTask = GetJsonAsync(client, TradersEndpoint, cancellationToken);
        await Task.WhenAll(itemsTask, tradersTask);

        using var itemsDocument = await itemsTask;
        using var tradersDocument = await tradersTask;
        var itemsElement = GetDataElement(itemsDocument.RootElement, "items");
        var traderNames = ReadTraderNames(GetDataRoot(tradersDocument.RootElement));
        if (itemsElement.EnumerateObject().MoveNext() is false || traderNames.Count == 0)
        {
            throw new InvalidDataException("The Tarkov price source returned an empty items or traders dataset.");
        }

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var catalogItems = await dbContext.CatalogItems
            .AsNoTracking()
            .Where(item => item.GameItemId != null)
            .Select(item => new
            {
                item.PageId,
                item.GameItemId,
                item.Name,
                item.CategoryKey,
                item.ImageSourceUrl,
                item.ImageStorageKey
            })
            .ToListAsync(cancellationToken);
        var catalogItemsByGameId = catalogItems
            .GroupBy(item => item.GameItemId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        if (catalogItemsByGameId.Count == 0)
        {
            throw new InvalidOperationException(
                "No Tarkov Wiki items have a game item ID yet. Run --import-tarkov-wiki before syncing prices.");
        }

        var updatedAt = DateTimeOffset.UtcNow;
        var pricesByItemAndOffer = new Dictionary<(long ItemPageId, string StatKey, string ContextKey), ItemStat>();
        var inventoryImageUrls = new Dictionary<long, string>();
        foreach (var itemProperty in itemsElement.EnumerateObject())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!catalogItemsByGameId.TryGetValue(itemProperty.Name, out var catalogItem))
            {
                continue;
            }

            if (catalogItem.CategoryKey == "weapon_mod"
                && QuizQuestionGenerator.GetWeaponModQuestionCategory(catalogItem.Name) == "weapon_mod:sight"
                && TryReadInventoryIconUrl(itemProperty.Value, out var inventoryImageUrl)
                && (!StringComparer.Ordinal.Equals(catalogItem.ImageSourceUrl, inventoryImageUrl)
                    || !HasInventoryImage(catalogItem.ImageStorageKey)))
            {
                inventoryImageUrls[catalogItem.PageId] = inventoryImageUrl;
            }

            AddOffers(
                itemProperty.Value,
                "sellToTrader",
                TraderSellPriceStatKey,
                "sell-to-trader",
                catalogItem.PageId,
                traderNames,
                updatedAt,
                pricesByItemAndOffer);
            AddOffers(
                itemProperty.Value,
                "buyFromTrader",
                TraderBuyPriceStatKey,
                "buy-from-trader",
                catalogItem.PageId,
                traderNames,
                updatedAt,
                pricesByItemAndOffer);
        }

        if (pricesByItemAndOffer.Count == 0)
        {
            throw new InvalidDataException(
                "The Tarkov price dataset had no merchant prices matching the imported Wiki item IDs.");
        }

        var downloadedInventoryImages = await DownloadInventoryImagesAsync(
            client,
            inventoryImageUrls,
            cancellationToken);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var priceCategories = new[]
        {
            (Key: TraderSellPriceStatKey, DisplayName: "merchant sale price"),
            (Key: TraderBuyPriceStatKey, DisplayName: "trader purchase price")
        };
        foreach (var (key, displayName) in priceCategories)
        {
            var category = await dbContext.StatCategories.FindAsync([key], cancellationToken);
            if (category is null)
            {
                category = new StatCategory
                {
                    Key = key,
                    DisplayName = displayName,
                    ValueKind = "number",
                    ComparisonMode = "numeric",
                    AliasesJson = "[]"
                };
                dbContext.StatCategories.Add(category);
            }
            else
            {
                category.DisplayName = displayName;
                category.ValueKind = "number";
                category.CanonicalUnit = null;
                category.ComparisonMode = "numeric";
            }
        }

        await dbContext.ItemStats
            .Where(stat => stat.StatCategoryKey == TraderSellPriceStatKey
                || stat.StatCategoryKey == TraderBuyPriceStatKey)
            .ExecuteDeleteAsync(cancellationToken);
        dbContext.ItemStats.AddRange(pricesByItemAndOffer.Values);

        if (downloadedInventoryImages.Count > 0)
        {
            var imagePageIds = downloadedInventoryImages.Keys.ToArray();
            var imageItems = await dbContext.CatalogItems
                .Where(item => imagePageIds.Contains(item.PageId))
                .ToListAsync(cancellationToken);
            if (imageItems.Count != downloadedInventoryImages.Count)
            {
                throw new InvalidOperationException(
                    "One or more Tarkov inventory icons could not be matched to their catalog items.");
            }

            foreach (var item in imageItems)
            {
                var image = downloadedInventoryImages[item.PageId];
                item.ImageSourceUrl = image.Url;
                item.ImageStorageKey = image.StorageKey;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        questionGenerator.RefreshCatalog();
        logger.LogInformation(
            "Synchronized {PriceCount} Tarkov trader offers for {ItemCount} catalog items and refreshed {ImageCount} inventory icons.",
            pricesByItemAndOffer.Count,
            pricesByItemAndOffer.Values.Select(price => price.ItemPageId).Distinct().Count(),
            downloadedInventoryImages.Count);
    }

    private bool HasInventoryImage(string? storageKey)
    {
        if (storageKey is null
            || !Path.GetFileNameWithoutExtension(storageKey).EndsWith("-inventory", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return File.Exists(Path.Combine(_imageDirectory, Path.GetFileName(storageKey)));
    }

    private static bool TryReadInventoryIconUrl(JsonElement item, out string imageUrl)
    {
        foreach (var propertyName in new[] { "iconLink", "gridImageLink" })
        {
            if (item.TryGetProperty(propertyName, out var imageElement)
                && imageElement.ValueKind == JsonValueKind.String
                && Uri.TryCreate(imageElement.GetString(), UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttps
                && StringComparer.OrdinalIgnoreCase.Equals(uri.Host, "assets.tarkov.dev"))
            {
                imageUrl = uri.AbsoluteUri;
                return true;
            }
        }

        imageUrl = string.Empty;
        return false;
    }

    private async Task<IReadOnlyDictionary<long, InventoryImageDownload>> DownloadInventoryImagesAsync(
        HttpClient client,
        IReadOnlyDictionary<long, string> imageUrls,
        CancellationToken cancellationToken)
    {
        if (imageUrls.Count == 0)
        {
            return new Dictionary<long, InventoryImageDownload>();
        }

        Directory.CreateDirectory(_imageDirectory);
        using var concurrencyLimit = new SemaphoreSlim(4);
        var downloadTasks = imageUrls.Select(async image =>
        {
            await concurrencyLimit.WaitAsync(cancellationToken);
            try
            {
                using var response = await client.GetAsync(
                    image.Value,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken);
                response.EnsureSuccessStatusCode();

                var extension = GetInventoryImageExtension(
                    response.Content.Headers.ContentType?.MediaType,
                    image.Value);
                var fileName = $"{image.Key}-inventory{extension}";
                await BoundedImageWriter.WriteAsync(
                    response.Content,
                    Path.Combine(_imageDirectory, fileName),
                    MaximumImageBytes,
                    cancellationToken);
                var storageKey = Path.Combine("images", fileName).Replace('\\', '/');
                return new InventoryImageDownload(image.Key, image.Value, storageKey);
            }
            catch (HttpRequestException exception)
            {
                logger.LogWarning(
                    exception,
                    "Could not download inventory icon for Tarkov catalog item {PageId}.",
                    image.Key);
                return null;
            }
            catch (InvalidDataException exception)
            {
                logger.LogWarning(
                    exception,
                    "Skipped an invalid or oversized inventory icon for Tarkov catalog item {PageId}.",
                    image.Key);
                return null;
            }
            finally
            {
                concurrencyLimit.Release();
            }
        });

        var downloads = await Task.WhenAll(downloadTasks);
        return downloads
            .OfType<InventoryImageDownload>()
            .ToDictionary(image => image.PageId);
    }

    private static string GetInventoryImageExtension(string? mediaType, string imageUrl)
    {
        var extension = mediaType?.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            _ => Path.GetExtension(new Uri(imageUrl).AbsolutePath).ToLowerInvariant()
        };
        if (extension is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif")
        {
            return extension;
        }

        throw new InvalidDataException($"The Tarkov API returned an unsupported inventory icon: {imageUrl}");
    }

    private static void AddOffers(
        JsonElement item,
        string offersProperty,
        string statCategoryKey,
        string offerDirection,
        long itemPageId,
        IReadOnlyDictionary<string, string> traderNames,
        DateTimeOffset updatedAt,
        IDictionary<(long ItemPageId, string StatKey, string ContextKey), ItemStat> pricesByItemAndOffer)
    {
        if (!item.TryGetProperty(offersProperty, out var offers)
            || offers.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var offer in offers.EnumerateArray())
        {
            if (!offer.TryGetProperty("trader", out var traderIdElement)
                || traderIdElement.ValueKind != JsonValueKind.String
                || !TryReadOfferPrice(offer, out var price, out var currency))
            {
                continue;
            }

            var traderId = traderIdElement.GetString();
            if (string.IsNullOrWhiteSpace(traderId)
                || !traderNames.TryGetValue(traderId, out var traderName))
            {
                continue;
            }

            var traderLevel = offerDirection == "buy-from-trader" ? ReadTraderLevel(offer) : null;
            var levelKey = traderLevel?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "any";
            var contextKey = $"trader:{traderId}:{offerDirection}:{currency}:level:{levelKey}";
            pricesByItemAndOffer[(itemPageId, statCategoryKey, contextKey)] = new ItemStat
            {
                ItemPageId = itemPageId,
                StatCategoryKey = statCategoryKey,
                NumericValue = price,
                Unit = currency,
                ContextKey = contextKey,
                ContextJson = JsonSerializer.Serialize(new
                {
                    traderId,
                    traderName,
                    offerDirection,
                    traderLevel,
                    currency,
                    source = "Tarkov.dev",
                    sourceUrl = PriceSourceUrl,
                    updatedAtUtc = updatedAt
                }),
                OriginalValue = $"{price.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)} {currency}"
            };
        }
    }

    private static bool TryReadOfferPrice(JsonElement offer, out double price, out string currency)
    {
        if (offer.TryGetProperty("price", out var priceElement)
            && TryReadNumber(priceElement, out price)
            && offer.TryGetProperty("currency", out var currencyElement)
            && currencyElement.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(currencyElement.GetString()))
        {
            currency = currencyElement.GetString()!.ToUpperInvariant();
            if (price > 0 && double.IsFinite(price))
            {
                return true;
            }
        }

        if (offer.TryGetProperty("priceRUB", out var rubPriceElement)
            && TryReadNumber(rubPriceElement, out price)
            && price > 0
            && double.IsFinite(price))
        {
            currency = "RUB";
            return true;
        }

        price = 0;
        currency = string.Empty;
        return false;
    }

    private static int? ReadTraderLevel(JsonElement offer) =>
        offer.TryGetProperty("minTraderLevel", out var traderLevel)
        && traderLevel.ValueKind == JsonValueKind.Number
        && traderLevel.TryGetInt32(out var value)
            ? value
            : null;

    private sealed record InventoryImageDownload(long PageId, string Url, string StorageKey);

    private static async Task<JsonDocument> GetJsonAsync(
        HttpClient client,
        string endpoint,
        CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(
            endpoint,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private static JsonElement GetDataRoot(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("The Tarkov price source response is missing the data object.");
        }

        return data;
    }

    private static JsonElement GetDataElement(JsonElement root, string propertyName)
    {
        var data = GetDataRoot(root);
        if (!data.TryGetProperty(propertyName, out var result)
            || result.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException(
                $"The Tarkov price source response is missing the data.{propertyName} object.");
        }

        return result;
    }

    private static Dictionary<string, string> ReadTraderNames(JsonElement traders)
    {
        const string nicknameSuffix = " Nickname";
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in traders.EnumerateObject())
        {
            if (!property.Name.EndsWith(nicknameSuffix, StringComparison.Ordinal)
                || property.Value.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var name = property.Value.GetString();
            if (!string.IsNullOrWhiteSpace(name))
            {
                names[property.Name[..^nicknameSuffix.Length]] = name;
            }
        }

        return names;
    }

    private static bool TryReadNumber(JsonElement element, out double value)
    {
        value = 0;
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.TryGetDouble(out value);
        }

        return element.ValueKind == JsonValueKind.String
            && double.TryParse(
                element.GetString(),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out value);
    }
}
