using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TenThousandHours.Configuration;
using TenThousandHours.Data;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>Stands in for the feed, the wiki API, the tile host and the wiki file host.</summary>
internal sealed class FakeWeb : HttpMessageHandler, IHttpClientFactory
{
    private readonly Dictionary<string, (string Title, string Text, long Revision)> _pages = [];
    private readonly Dictionary<string, string> _wikiFiles = new(StringComparer.OrdinalIgnoreCase);

    public string FeedJson { get; set; } = Feed(("unrelated", "Something else", ["mods"], null));
    public bool FeedFails { get; set; }

    /// <summary>The English file of the feed: "{id} ShortName" keys.</summary>
    public string ItemsEnglishJson { get; set; } = """{"data":{}}""";
    public HashSet<string> FailingUrls { get; } = [];

    /// <summary>Category title (without "Category:") to the pages it lists: page id and the title it is listed under.</summary>
    public Dictionary<string, List<(long PageId, string Title)>> Categories { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the recent-changes list answers: page id, revision and title of an edit.</summary>
    public List<(long PageId, long Revision, string Title)> RecentChanges { get; } = [];

    /// <summary>When true, every request for page contents answers HTTP 500.</summary>
    public bool PageContentsFail { get; set; }

    /// <summary>When true, every request for the pages using a template answers HTTP 500.</summary>
    public bool TemplateListingFails { get; set; }
    public int PageContentRequests => Requests.Count(url => url.Contains("wiki.test/api.php", StringComparison.Ordinal) && url.Contains("prop=revisions", StringComparison.Ordinal));
    public List<string> Requests { get; } = [];

    public int Count(string hostPart) => Requests.Count(url => url.Contains(hostPart, StringComparison.Ordinal));
    public int WikiApiRequests => Count("wiki.test/api.php");
    public int ImageDownloads => Count("assets.test/") + Count("files.test/");

    public void AddPage(long pageId, string title, string wikitext, long revision = 1) =>
        _pages[pageId.ToString()] = (title, wikitext, revision);

    /// <summary>A file the wiki knows. Its download URL is https://files.test/{name}.</summary>
    public void AddWikiFile(string name) => _wikiFiles[name] = $"https://files.test/{Uri.EscapeDataString(name)}";

    public static string Feed(params (string Id, string? WikiTitle, string[] Types, string? DefaultPreset)[] items)
    {
        var entries = items.ToDictionary(
            item => item.Id,
            item => (object)new Dictionary<string, object?>
            {
                ["types"] = item.Types,
                ["wikiLink"] = item.WikiTitle is null ? null : "https://escapefromtarkov.fandom.com/wiki/" + Uri.EscapeDataString(item.WikiTitle.Replace(' ', '_')).Replace("%2C", ","),
                ["gridImageLink"] = $"https://assets.test/{item.Id}-grid-image.webp",
                ["properties"] = item.DefaultPreset is null ? null : new { defaultPreset = item.DefaultPreset },
                ["sellToTrader"] = new[] { new { trader = "t1", price = 100, currency = "RUB" } }
            });
        return JsonSerializer.Serialize(new { data = new { items = entries } });
    }

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false)
    {
        BaseAddress = name == "tarkov-price-data" ? new Uri("https://json.tarkov.dev/") : new Uri("https://wiki.test/api.php")
    };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        Requests.Add(url);
        if (FailingUrls.Contains(url))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        if (url.StartsWith("https://json.tarkov.dev/regular/items_en", StringComparison.Ordinal))
        {
            return Task.FromResult(Json(ItemsEnglishJson));
        }

        if (url.StartsWith("https://json.tarkov.dev/regular/items", StringComparison.Ordinal))
        {
            return Task.FromResult(FeedFails
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : Json(FeedJson));
        }

        if (url.StartsWith("https://json.tarkov.dev/regular/traders_en", StringComparison.Ordinal))
        {
            return Task.FromResult(Json("""{"data":{"t1 Nickname":"Prapor"}}"""));
        }

        if (url.StartsWith("https://wiki.test/api.php", StringComparison.Ordinal))
        {
            if (PageContentsFail && url.Contains("prop=revisions", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            if (TemplateListingFails && url.Contains("list=embeddedin", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            return Task.FromResult(Json(WikiApi(request.RequestUri.Query)));
        }

        if (url.StartsWith("https://assets.test/", StringComparison.Ordinal))
        {
            return Task.FromResult(Image("image/webp", url));
        }

        return Task.FromResult(Image("image/png", url));
    }

    private string WikiApi(string query)
    {
        var parameters = System.Web.HttpUtility.ParseQueryString(query);
        if (parameters["prop"] == "imageinfo")
        {
            var pages = new Dictionary<string, object>();
            var id = -1;
            foreach (var title in (parameters["titles"] ?? string.Empty).Split('|'))
            {
                var name = title["File:".Length..];
                pages[id.ToString()] = _wikiFiles.TryGetValue(name, out var url)
                    ? new { title, imageinfo = new[] { new { url, width = 64, height = 64 } } }
                    : new { title, imageinfo = (object[]?)null };
                id--;
            }

            return JsonSerializer.Serialize(new { query = new { pages } });
        }

        if (parameters["list"] == "embeddedin")
        {
            var template = parameters["eititle"]!["Template:".Length..].ToLowerInvariant();
            var users = _pages
                .Where(page => page.Value.Text.Contains("{{" + template, StringComparison.OrdinalIgnoreCase))
                .Select(page => new { pageid = long.Parse(page.Key), ns = 0, title = page.Value.Title });
            return JsonSerializer.Serialize(new { query = new { embeddedin = users } });
        }

        if (parameters["list"] == "categorymembers")
        {
            var members = Categories.TryGetValue(parameters["cmtitle"]!["Category:".Length..], out var listed) ? listed : [];
            return JsonSerializer.Serialize(new
            {
                query = new { categorymembers = members.Select(member => new { pageid = member.PageId, ns = 0, title = member.Title }) }
            });
        }

        if (parameters["list"] == "recentchanges")
        {
            return JsonSerializer.Serialize(new
            {
                query = new
                {
                    recentchanges = RecentChanges.Select((change, index) => new
                    {
                        rcid = index + 1,
                        pageid = change.PageId,
                        revid = change.Revision,
                        ns = 0,
                        title = change.Title,
                        timestamp = "2026-01-01T00:00:00Z"
                    })
                }
            });
        }

        var result = new Dictionary<string, object>();
        foreach (var pageId in (parameters["pageids"] ?? string.Empty).Split('|'))
        {
            if (_pages.TryGetValue(pageId, out var page))
            {
                result[pageId] = new
                {
                    pageid = long.Parse(pageId),
                    ns = 0,
                    title = page.Title,
                    revisions = new[]
                    {
                        new
                        {
                            revid = page.Revision,
                            timestamp = "2026-01-01T00:00:00Z",
                            slots = new { main = new Dictionary<string, string> { ["*"] = page.Text } }
                        }
                    }
                };
            }
        }

        return JsonSerializer.Serialize(new { query = new { pages = result } });
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Image(string mediaType, string url)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes("image:" + url));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }
}

public sealed class ItemImageTests : IAsyncLifetime
{
    private readonly TestCatalog _catalog = new();
    private readonly FakeWeb _web = new();
    private readonly string _imageDirectory = Path.Combine(Path.GetTempPath(), "tth-images-" + Guid.NewGuid().ToString("N"));

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_imageDirectory);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _catalog.DisposeAsync();
        try { Directory.Delete(_imageDirectory, recursive: true); } catch (IOException) { }
    }

    private static (string, string?, string[], string?) Entry(string id, string? title, string type = "mods", string? preset = null) =>
        (id, title, [type], preset);

    private CatalogItem AddItem(string name, string? gameItemId = null)
    {
        var item = _catalog.Add("Item", name);
        item.GameItemId = gameItemId;
        return item;
    }

    private ItemImageSync CreateSync() => new(
        new TarkovFeedSource(_web),
        new WikiCatalogApiClient(_web, Options.Create(new WikiSyncOptions { ApiUrl = "https://wiki.test/api.php" })),
        _catalog,
        TestCatalog.CreateGenerator(_catalog),
        _web,
        new ImageStore(_imageDirectory),
        NullLogger<ItemImageSync>.Instance);

    private async Task<CatalogItem> ReloadAsync(long pageId)
    {
        await using var db = _catalog.CreateDbContext();
        return await db.CatalogItems.AsNoTracking().SingleAsync(item => item.PageId == pageId);
    }

    private bool HasFile(string name) => File.Exists(Path.Combine(_imageDirectory, name));

    [Fact]
    public async Task A_matching_item_gets_its_tile_and_the_page_is_never_read()
    {
        var item = AddItem("Bolt", "aaa");
        _web.FeedJson = FakeWeb.Feed(Entry("aaa", "Bolt"));
        await _catalog.SaveAsync(CancellationToken.None);

        var result = await CreateSync().SyncAsync(CancellationToken.None);

        var row = await ReloadAsync(item.PageId);
        Assert.Equal("tile", row.ImageSource);
        Assert.Equal("https://assets.test/aaa-grid-image.webp", row.ImageSourceUrl);
        Assert.Equal($"images/{item.PageId}.webp", row.ImageStorageKey);
        Assert.True(HasFile($"{item.PageId}.webp"));
        Assert.Equal(0, result.PageRequests);
        Assert.Equal(0, _web.WikiApiRequests);
    }

    [Fact]
    public async Task The_short_name_printed_on_the_tile_is_stored_and_follows_the_feed()
    {
        var matched = AddItem("Bolt", "aaa");
        var unmatched = AddItem("Nothing", "zzz");
        _web.FeedJson = FakeWeb.Feed(Entry("aaa", "Bolt"));
        _web.ItemsEnglishJson = """{"data":{"aaa ShortName":"BLT 7.62","aaa Name":"Bolt","zzz ShortName":"ZZ"}}""";
        await _catalog.SaveAsync(CancellationToken.None);

        await CreateSync().SyncAsync(CancellationToken.None);
        Assert.Equal("BLT 7.62", (await ReloadAsync(matched.PageId)).FeedShortName);
        Assert.Null((await ReloadAsync(unmatched.PageId)).FeedShortName);

        _web.ItemsEnglishJson = """{"data":{"aaa ShortName":"BLT"}}""";
        await CreateSync().SyncAsync(CancellationToken.None);
        Assert.Equal("BLT", (await ReloadAsync(matched.PageId)).FeedShortName);
    }

    [Fact]
    public async Task An_outdated_node_falls_back_to_the_page_title_from_the_wiki_link()
    {
        var item = AddItem("Drive, secure (flash)", "old-id");
        _web.FeedJson = FakeWeb.Feed(Entry("new-id", "Drive, secure (flash)"));
        await _catalog.SaveAsync(CancellationToken.None);

        await CreateSync().SyncAsync(CancellationToken.None);

        Assert.Equal("https://assets.test/new-id-grid-image.webp", (await ReloadAsync(item.PageId)).ImageSourceUrl);
    }

    [Fact]
    public async Task A_weapon_uses_the_tile_of_its_default_preset()
    {
        var gun = AddItem("Glock 17", "gun1");
        _web.FeedJson = FakeWeb.Feed(
            Entry("gun1", "Glock 17", "gun", preset: "preset1"),
            Entry("preset1", "Glock 17", "preset"));
        await _catalog.SaveAsync(CancellationToken.None);

        await CreateSync().SyncAsync(CancellationToken.None);

        var row = await ReloadAsync(gun.PageId);
        Assert.Equal("preset-tile", row.ImageSource);
        Assert.Equal("https://assets.test/preset1-grid-image.webp", row.ImageSourceUrl);
    }

    [Fact]
    public async Task A_weapon_without_a_default_preset_uses_its_own_tile()
    {
        var gun = AddItem("Old gun", "gun2");
        _web.FeedJson = FakeWeb.Feed(Entry("gun2", "Old gun", "gun"));
        await _catalog.SaveAsync(CancellationToken.None);

        await CreateSync().SyncAsync(CancellationToken.None);

        Assert.Equal("tile", (await ReloadAsync(gun.PageId)).ImageSource);
    }

    [Fact]
    public async Task An_item_without_a_tile_uses_the_wiki_icon_then_the_render_then_nothing()
    {
        var withIcon = AddItem("With icon");
        var hiddenIcon = AddItem("Hidden icon weapon");
        var renderOnly = AddItem("Render only");
        var nothing = AddItem("Nothing");
        _web.FeedJson = FakeWeb.Feed(Entry("unrelated", "Something else"));
        _web.AddPage(withIcon.PageId, withIcon.Name, "{{Infobox item\n|image = Render A.png\n|icon = Icon A.png\n}}");
        _web.AddPage(hiddenIcon.PageId, hiddenIcon.Name,
            "{{Infobox weapon\n|image = Gun.png\n|Gun icon.png     (Icon is hidden on purpose, placed here for accessibility)\n|type = Pistol\n}}");
        _web.AddPage(renderOnly.PageId, renderOnly.Name, "{{Infobox item\n|image = Render C.png\n|icon =\n}}");
        _web.AddPage(nothing.PageId, nothing.Name, "{{Infobox item\n|image =\n}}");
        foreach (var file in new[] { "Icon A.png", "Gun icon.png", "Gun.png", "Render A.png", "Render C.png" })
        {
            _web.AddWikiFile(file);
        }

        await _catalog.SaveAsync(CancellationToken.None);
        await CreateSync().SyncAsync(CancellationToken.None);

        var a = await ReloadAsync(withIcon.PageId);
        Assert.Equal(("icon", "https://files.test/Icon%20A.png"), (a.ImageSource, a.ImageSourceUrl));
        Assert.Equal("images/" + withIcon.PageId + ".png", a.ImageStorageKey);
        var b = await ReloadAsync(hiddenIcon.PageId);
        Assert.Equal(("icon", "https://files.test/Gun%20icon.png"), (b.ImageSource, b.ImageSourceUrl));
        var c = await ReloadAsync(renderOnly.PageId);
        Assert.Equal(("image", "https://files.test/Render%20C.png"), (c.ImageSource, c.ImageSourceUrl));
        var d = await ReloadAsync(nothing.PageId);
        Assert.Null(d.ImageStorageKey);
        Assert.Null(d.ImageSource);
    }

    [Fact]
    public async Task An_icon_the_wiki_does_not_have_falls_back_to_the_render()
    {
        var item = AddItem("Broken icon");
        _web.FeedJson = FakeWeb.Feed(Entry("unrelated", "Something else"));
        _web.AddPage(item.PageId, item.Name, "{{Infobox item\n|image = Render.png\n|icon = Missing.png\n}}");
        _web.AddWikiFile("Render.png");
        await _catalog.SaveAsync(CancellationToken.None);

        await CreateSync().SyncAsync(CancellationToken.None);

        Assert.Equal("image", (await ReloadAsync(item.PageId)).ImageSource);
    }

    [Fact]
    public async Task A_dead_tile_link_falls_back_to_the_wiki_until_the_tile_works()
    {
        var withIcon = AddItem("Dead tile with icon", "aaa");
        var renderOnly = AddItem("Dead tile with render", "bbb");
        var guessed = AddItem("Dead tile with the old guess", "ccc");
        guessed.ImageSourceUrl = "https://static.wikia.nocookie.net/old/Guess.png";
        guessed.ImageStorageKey = $"images/{guessed.PageId}.webp";
        var nothing = AddItem("Dead tile and no wiki picture", "ddd");
        _web.FeedJson = FakeWeb.Feed(
            Entry("aaa", withIcon.Name), Entry("bbb", renderOnly.Name), Entry("ccc", guessed.Name), Entry("ddd", nothing.Name));
        foreach (var id in new[] { "aaa", "bbb", "ccc", "ddd" })
        {
            _web.FailingUrls.Add($"https://assets.test/{id}-grid-image.webp");
        }

        _web.AddPage(withIcon.PageId, withIcon.Name, "{{Infobox item\n|image = Render A.png\n|icon = Icon A.png\n}}");
        _web.AddPage(renderOnly.PageId, renderOnly.Name, "{{Infobox item\n|image = Render B.png\n}}");
        _web.AddPage(guessed.PageId, guessed.Name, "{{Infobox item\n|image = Render C.png\n}}");
        _web.AddPage(nothing.PageId, nothing.Name, "{{Infobox item\n|image =\n}}");
        foreach (var file in new[] { "Icon A.png", "Render A.png", "Render B.png", "Render C.png" })
        {
            _web.AddWikiFile(file);
        }

        await _catalog.SaveAsync(CancellationToken.None);
        File.WriteAllText(Path.Combine(_imageDirectory, $"{guessed.PageId}.webp"), "old");

        var first = await CreateSync().SyncAsync(CancellationToken.None);

        Assert.Equal((3, 4), (first.Downloaded, first.DownloadsFailed));
        Assert.Equal("icon", (await ReloadAsync(withIcon.PageId)).ImageSource);
        Assert.True(HasFile($"{withIcon.PageId}.png"));
        Assert.Equal("image", (await ReloadAsync(renderOnly.PageId)).ImageSource);
        Assert.Equal("https://files.test/Render%20C.png", (await ReloadAsync(guessed.PageId)).ImageSourceUrl);
        Assert.False(HasFile($"{guessed.PageId}.webp"));
        Assert.Null((await ReloadAsync(nothing.PageId)).ImageStorageKey);

        // Still dead: the wiki picture stays and is not downloaded again.
        var second = await CreateSync().SyncAsync(CancellationToken.None);
        Assert.Equal(0, second.Downloaded);
        Assert.Equal("icon", (await ReloadAsync(withIcon.PageId)).ImageSource);

        _web.FailingUrls.Clear();
        await CreateSync().SyncAsync(CancellationToken.None);
        Assert.Equal("tile", (await ReloadAsync(withIcon.PageId)).ImageSource);
        Assert.True(HasFile($"{withIcon.PageId}.webp"));
        Assert.False(HasFile($"{withIcon.PageId}.png"));
    }

    [Fact]
    public async Task The_old_wiki_guess_is_removed_when_nothing_is_wanted()
    {
        var item = AddItem("Guessed");
        item.ImageSourceUrl = "https://static.wikia.nocookie.net/old/Reticle.png";
        item.ImageStorageKey = $"images/{item.PageId}.webp";
        _web.AddPage(item.PageId, item.Name, "{{Infobox item\n|type = Info item\n}}");
        await _catalog.SaveAsync(CancellationToken.None);
        File.WriteAllText(Path.Combine(_imageDirectory, $"{item.PageId}.webp"), "old");

        await CreateSync().SyncAsync(CancellationToken.None);

        var row = await ReloadAsync(item.PageId);
        Assert.Null(row.ImageStorageKey);
        Assert.Null(row.ImageSourceUrl);
        Assert.False(HasFile($"{item.PageId}.webp"));
    }

    [Fact]
    public async Task A_second_sync_downloads_nothing_and_asks_the_wiki_nothing()
    {
        var tile = AddItem("Tile item", "aaa");
        var icon = AddItem("Icon item");
        _web.FeedJson = FakeWeb.Feed(Entry("aaa", "Tile item"));
        _web.AddPage(icon.PageId, icon.Name, "{{Infobox item\n|icon = Icon.png\n}}");
        _web.AddWikiFile("Icon.png");
        await _catalog.SaveAsync(CancellationToken.None);

        var first = await CreateSync().SyncAsync(CancellationToken.None);
        Assert.Equal(2, first.Downloaded);
        Assert.Equal(1, first.PageRequests);
        Assert.Equal(1, first.ImageInfoRequests);
        _web.Requests.Clear();

        var second = await CreateSync().SyncAsync(CancellationToken.None);

        Assert.Equal(0, second.Downloaded);
        Assert.Equal(0, second.PageRequests);
        Assert.Equal(0, second.ImageInfoRequests);
        Assert.Equal(2, second.Unchanged);
        Assert.Equal(0, _web.ImageDownloads);
        Assert.Equal(0, _web.WikiApiRequests);
        Assert.Equal(("tile", "icon"), ((await ReloadAsync(tile.PageId)).ImageSource, (await ReloadAsync(icon.PageId)).ImageSource));
    }

    [Fact]
    public async Task A_page_re_imported_with_a_new_revision_is_resolved_again_but_not_downloaded_when_the_url_is_the_same()
    {
        var item = AddItem("Icon item");
        _web.FeedJson = FakeWeb.Feed(Entry("unrelated", "Something else"));
        _web.AddPage(item.PageId, item.Name, "{{Infobox item\n|icon = Icon.png\n}}");
        _web.AddWikiFile("Icon.png");
        await _catalog.SaveAsync(CancellationToken.None);
        await CreateSync().SyncAsync(CancellationToken.None);
        _web.Requests.Clear();

        // What the importer does for a changed page: new file name set, ImageSourceFile reset.
        await using (var db = _catalog.CreateDbContext())
        {
            var row = await db.CatalogItems.SingleAsync(TestContext.Current.CancellationToken);
            row.ImageSourceFile = null;
            row.ImageFilesRevisionId = 2;
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var result = await CreateSync().SyncAsync(CancellationToken.None);

        Assert.Equal(1, result.ImageInfoRequests);
        Assert.Equal(0, result.Downloaded);
        Assert.Equal(0, _web.ImageDownloads);
    }

    [Fact]
    public async Task A_failed_download_keeps_the_old_file_and_url_and_is_retried()
    {
        var item = AddItem("Bolt", "aaa");
        item.ImageSourceUrl = "https://assets.test/old-grid-image.webp";
        item.ImageSource = "tile";
        item.ImageStorageKey = $"images/{item.PageId}.webp";
        _web.FeedJson = FakeWeb.Feed(Entry("aaa", "Bolt"));
        _web.FailingUrls.Add("https://assets.test/aaa-grid-image.webp");
        await _catalog.SaveAsync(CancellationToken.None);
        File.WriteAllText(Path.Combine(_imageDirectory, $"{item.PageId}.webp"), "old");

        var result = await CreateSync().SyncAsync(CancellationToken.None);

        Assert.Equal(1, result.DownloadsFailed);
        var row = await ReloadAsync(item.PageId);
        Assert.Equal("https://assets.test/old-grid-image.webp", row.ImageSourceUrl);
        Assert.Equal("old", File.ReadAllText(Path.Combine(_imageDirectory, $"{item.PageId}.webp")));

        _web.FailingUrls.Clear();
        await CreateSync().SyncAsync(CancellationToken.None);
        Assert.Equal("https://assets.test/aaa-grid-image.webp", (await ReloadAsync(item.PageId)).ImageSourceUrl);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failed_or_empty_feed_changes_nothing(bool feedFails)
    {
        var tile = AddItem("Has tile", "aaa");
        tile.ImageSource = "tile";
        tile.ImageSourceUrl = "https://assets.test/aaa-grid-image.webp";
        tile.ImageStorageKey = $"images/{tile.PageId}.webp";
        var legacy = AddItem("Legacy");
        legacy.ImageSourceUrl = "https://static.wikia.nocookie.net/old/Reticle.png";
        legacy.ImageStorageKey = $"images/{legacy.PageId}.webp";
        _web.AddPage(legacy.PageId, legacy.Name, "{{Infobox item\n|icon = Icon.png\n}}");
        _web.AddWikiFile("Icon.png");
        _web.FeedFails = feedFails;
        _web.FeedJson = FakeWeb.Feed();
        await _catalog.SaveAsync(CancellationToken.None);
        File.WriteAllText(Path.Combine(_imageDirectory, $"{tile.PageId}.webp"), "tile");
        File.WriteAllText(Path.Combine(_imageDirectory, $"{legacy.PageId}.webp"), "legacy");

        var result = await CreateSync().SyncAsync(CancellationToken.None);

        Assert.True(result.Skipped);
        Assert.Equal("tile", (await ReloadAsync(tile.PageId)).ImageSource);
        Assert.Equal("legacy", File.ReadAllText(Path.Combine(_imageDirectory, $"{legacy.PageId}.webp")));
        Assert.Equal(0, _web.ImageDownloads);
        Assert.Equal(0, _web.WikiApiRequests);
    }

    [Fact]
    public async Task An_item_with_a_tile_never_falls_back_to_the_wiki_when_the_feed_lacks_it()
    {
        var tile = AddItem("Has tile", "aaa");
        tile.ImageSource = "tile";
        tile.ImageSourceUrl = "https://assets.test/aaa-grid-image.webp";
        tile.ImageStorageKey = $"images/{tile.PageId}.webp";
        tile.WikiIconFile = "Icon.png";
        tile.ImageFilesRevisionId = 1;
        _web.FeedJson = FakeWeb.Feed(Entry("other", "Other"));
        _web.AddWikiFile("Icon.png");
        await _catalog.SaveAsync(CancellationToken.None);
        File.WriteAllText(Path.Combine(_imageDirectory, $"{tile.PageId}.webp"), "tile");

        await CreateSync().SyncAsync(CancellationToken.None);

        var row = await ReloadAsync(tile.PageId);
        Assert.Equal("tile", row.ImageSource);
        Assert.Equal(0, _web.ImageDownloads);
    }

    [Fact]
    public async Task A_changed_extension_removes_the_old_file_only_after_the_new_one_is_stored()
    {
        var item = AddItem("Icon item");
        item.ImageSourceUrl = "https://static.wikia.nocookie.net/old/Guess.png";
        item.ImageStorageKey = $"images/{item.PageId}.png";
        _web.FeedJson = FakeWeb.Feed(Entry("unrelated", "Something else"));
        _web.AddPage(item.PageId, item.Name, "{{Infobox item\n|icon = Icon.png\n}}");
        _web.AddWikiFile("Icon.png");
        await _catalog.SaveAsync(CancellationToken.None);
        File.WriteAllText(Path.Combine(_imageDirectory, $"{item.PageId}.png"), "old");
        File.WriteAllText(Path.Combine(_imageDirectory, $"{item.PageId}.jpg"), "older");
        File.WriteAllText(Path.Combine(_imageDirectory, $"{item.PageId}0.png"), "another page");

        // The icon is a webp now: the key changes from .png to .webp.
        _web.FeedJson = FakeWeb.Feed(Entry("zzz", "Icon item"));
        item.GameItemId = null;
        await using (var db = _catalog.CreateDbContext())
        {
            var row = await db.CatalogItems.SingleAsync(TestContext.Current.CancellationToken);
            row.GameItemId = "zzz";
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateSync().SyncAsync(CancellationToken.None);

        var stored = await ReloadAsync(item.PageId);
        Assert.Equal($"images/{item.PageId}.webp", stored.ImageStorageKey);
        Assert.True(HasFile($"{item.PageId}.webp"));
        Assert.False(HasFile($"{item.PageId}.png"));
        Assert.False(HasFile($"{item.PageId}.jpg"));
        Assert.True(HasFile($"{item.PageId}0.png"));
    }

    [Fact]
    public async Task A_failed_download_keeps_the_old_file_even_when_the_extension_would_change()
    {
        var item = AddItem("Bolt", "aaa");
        item.ImageStorageKey = $"images/{item.PageId}.png";
        item.ImageSourceUrl = "https://static.wikia.nocookie.net/old/Guess.png";
        _web.FeedJson = FakeWeb.Feed(Entry("aaa", "Bolt"));
        _web.FailingUrls.Add("https://assets.test/aaa-grid-image.webp");
        await _catalog.SaveAsync(CancellationToken.None);
        File.WriteAllText(Path.Combine(_imageDirectory, $"{item.PageId}.png"), "old");

        await CreateSync().SyncAsync(CancellationToken.None);

        Assert.True(HasFile($"{item.PageId}.png"));
        Assert.Equal($"images/{item.PageId}.png", (await ReloadAsync(item.PageId)).ImageStorageKey);
    }

    [Fact]
    public async Task Prices_come_from_the_base_item_and_not_from_its_presets()
    {
        var gun = AddItem("Glock 17", "gun1");
        var bolt = AddItem("Bolt", "aaa");
        _web.FeedJson = FakeWeb.Feed(
            Entry("gun1", "Glock 17", "gun", preset: "preset1"),
            Entry("preset1", "Glock 17", "preset"),
            Entry("aaa", "Bolt"));
        await _catalog.SaveAsync(CancellationToken.None);
        var prices = new TarkovTraderPriceSyncClient(
            _web, new TarkovFeedSource(_web), _catalog, TestCatalog.CreateGenerator(_catalog),
            NullLogger<TarkovTraderPriceSyncClient>.Instance);

        await prices.SyncPricesAsync(CancellationToken.None);

        await using var db = _catalog.CreateDbContext();
        var priced = await db.ItemStats
            .Where(stat => stat.StatCategoryKey == "vendor_price")
            .Select(stat => stat.ItemPageId)
            .Distinct()
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal([gun.PageId, bolt.PageId], priced.Order().ToArray());
    }
}

public sealed class FeedItemMatcherTests
{
    private static TarkovFeedItems Feed(params (string Id, string? WikiTitle, string[] Types, string? DefaultPreset)[] items)
    {
        var document = JsonDocument.Parse(JsonDocument.Parse(FakeWeb.Feed(items)).RootElement.GetProperty("data").GetProperty("items").GetRawText());
        return TarkovFeedItems.Parse(document.RootElement);
    }

    private static (string, string?, string[], string?) E(string id, string? title, string type = "mods", string? preset = null) =>
        (id, title, [type], preset);

    [Fact]
    public void A_game_item_id_beats_the_title()
    {
        var feed = Feed(E("a", "Some page"), E("b", "Other page"));
        var matcher = FeedItemMatcher.Create(feed, [new CatalogItemRef(1, "b", "Some page", true)]);

        Assert.Equal("b", matcher.FeedItemFor(1)!.Id);
        Assert.Equal(FeedMatchKind.GameItemId, matcher.KindFor(1));
        Assert.Equal(1, matcher.PageIdFor("b"));
        Assert.Null(matcher.PageIdFor("a"));
    }

    [Theory]
    [InlineData("Glock_17_9x19_pistol", "Glock 17 9x19 pistol")]
    [InlineData("%22Obdolbos_N%22_cocktail_injector", "\"Obdolbos N\" cocktail injector")]
    [InlineData("MP-133_12ga_pump-action_shotgun#Stats", "MP-133 12ga pump-action shotgun")]
    public void The_page_title_is_url_decoded_with_underscores_as_spaces(string linkTail, string title)
    {
        Assert.Equal(title, TarkovFeedItems.WikiTitleFromLink("https://escapefromtarkov.fandom.com/wiki/" + linkTail));
        var feed = Feed(E("a", title));
        var matcher = FeedItemMatcher.Create(feed, [new CatalogItemRef(1, "outdated", title, true)]);
        Assert.Equal("a", matcher.FeedItemFor(1)!.Id);
        Assert.Equal(FeedMatchKind.PageTitle, matcher.KindFor(1));
    }

    [Fact]
    public void Several_ids_on_one_page_use_the_first_one_the_feed_has()
    {
        var feed = Feed(E("b", null), E("c", null));
        var matcher = FeedItemMatcher.Create(feed, [new CatalogItemRef(1, "a b c", "Variant page", true)]);

        Assert.Equal("b", matcher.FeedItemFor(1)!.Id);
    }

    [Fact]
    public void A_preset_is_never_matched_even_by_id_or_by_the_shared_title()
    {
        var feed = Feed(E("gun", "Glock 17", "gun", "preset"), E("preset", "Glock 17", "preset"));
        var viaId = FeedItemMatcher.Create(feed, [new CatalogItemRef(1, "preset", "Other title", true)]);
        var viaTitle = FeedItemMatcher.Create(feed, [new CatalogItemRef(2, null, "Glock 17", true)]);

        Assert.Null(viaId.FeedItemFor(1));
        Assert.Equal("gun", viaTitle.FeedItemFor(2)!.Id);
        Assert.Null(viaTitle.PageIdFor("preset"));
        Assert.Equal("preset", viaTitle.FeedItemFor(2)!.DefaultPresetId);
    }

    [Fact]
    public void Two_catalog_items_for_one_feed_item_give_it_to_the_one_with_the_same_title_and_count_the_other()
    {
        var feed = Feed(E("a", "Right half"));
        var matcher = FeedItemMatcher.Create(feed,
        [
            new CatalogItemRef(1, "a", "Left half", true),
            new CatalogItemRef(2, "a", "Right half", true)
        ]);

        Assert.Null(matcher.FeedItemFor(1));
        Assert.Equal("a", matcher.FeedItemFor(2)!.Id);
        Assert.Equal(2, matcher.PageIdFor("a"));
        Assert.Equal(1, matcher.LostToAnotherItem);
    }

    [Fact]
    public void An_id_match_beats_a_title_match_for_the_same_feed_item()
    {
        var feed = Feed(E("a", "Blood sample"));
        var matcher = FeedItemMatcher.Create(feed,
        [
            new CatalogItemRef(1, "outdated", "Blood sample", true),
            new CatalogItemRef(2, "a", "Blood sample (Halloween)", true)
        ]);

        Assert.Equal(2, matcher.PageIdFor("a"));
        Assert.Null(matcher.FeedItemFor(1));
    }

    [Fact]
    public void A_title_shared_by_several_feed_items_is_ambiguous_and_skipped()
    {
        var feed = Feed(E("a", "Same page"), E("b", "Same page"));
        var matcher = FeedItemMatcher.Create(feed, [new CatalogItemRef(1, null, "Same page", true)]);

        Assert.Null(matcher.FeedItemFor(1));
        Assert.Equal(1, matcher.AmbiguousTitles);
    }

    [Fact]
    public void The_result_does_not_depend_on_the_order_of_the_catalog()
    {
        var feed = Feed(E("a", "X"));
        var items = new[] { new CatalogItemRef(1, "a", "X", false), new CatalogItemRef(2, "a", "Y", true) };

        var one = FeedItemMatcher.Create(feed, items);
        var two = FeedItemMatcher.Create(feed, items.Reverse());

        Assert.Equal(one.PageIdFor("a"), two.PageIdFor("a"));
    }
}

public sealed class InfoboxImageFileTests
{
    private static InfoboxImageFiles Files(string wikitext) =>
        WikiCatalogParser.ReadImageFiles(WikiCatalogParser.ParseInfobox(wikitext)!);

    [Fact]
    public void Reads_the_icon_and_image_fields()
    {
        var files = Files("{{Infobox item\n|image = Secure Flash drive.png\n|icon = Secure Flash drive Icon.png\n}}");

        Assert.Equal("Secure Flash drive Icon.png", files.Icon);
        Assert.Equal("Secure Flash drive.png", files.Image);
    }

    [Fact]
    public void Reads_the_hidden_icon_of_a_weapon()
    {
        var files = Files(
            "{{Infobox weapon\n|image              =Glock17.png\n|image size         =\n"
            + "|Glock17 icon.png     (Icon is hidden on purpose, placed here for accessibility)\n|icon size          =\n|type = Pistol\n}}");

        Assert.Equal("Glock17 icon.png", files.Icon);
        Assert.Equal("Glock17.png", files.Image);
    }

    [Theory]
    [InlineData("[[File:Foo bar.png|64px]]", "Foo bar.png")]
    [InlineData("File:Foo_bar.png", "Foo bar.png")]
    [InlineData("Foo (x).png<!-- note -->", "Foo (x).png")]
    [InlineData("", null)]
    [InlineData("not an image", null)]
    public void Cleans_a_file_name(string raw, string? expected) =>
        Assert.Equal(expected, WikiCatalogParser.ToImageFileName(raw));

    [Fact]
    public void A_stat_in_a_named_field_is_not_taken_as_an_unnamed_icon()
    {
        var files = Files("{{Infobox item\n|type = Barter\n|weight = 1 kg\n}}");

        Assert.Null(files.Icon);
        Assert.Null(files.Image);
    }
}
