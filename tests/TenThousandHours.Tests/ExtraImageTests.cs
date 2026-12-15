using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TenThousandHours.Data;
using TenThousandHours.Questions;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

public sealed class ItemNameTypesTests
{
    [Theory]
    [InlineData("Assault rifle", "AKM", true)]
    [InlineData("Pistol", "Glock 17", true)]
    [InlineData("Household item", "Zibbo lighter", true)]
    [InlineData("Valuables", "Roler Submariner gold wrist watch", true)]
    [InlineData("Tools", "Pliers", true)]
    [InlineData("scope", "Hensoldt", true)]
    [InlineData("Magazine", "Magpul PMAG", false)]
    [InlineData("Mount", "Dovetail", false)]
    [InlineData("Round", "5.56x45 M855", false)]
    [InlineData("Mask", "Balaclava", false)]
    [InlineData("Heavy Armor plate", "Slick", false)]
    [InlineData("Quest item", "Marked key", false)]
    [InlineData("Scope", "Rail adapter scope", false)]
    [InlineData("Household item", "Printer paper cover", false)]
    [InlineData("Household item", "Wedding ring", false)]
    [InlineData(null, "AKM", false)]
    public void The_allow_list_the_deny_list_and_the_name_patterns_decide(string? type, string name, bool expected) =>
        Assert.Equal(expected, ItemNameTypes.IsAllowed(type, name));

    [Fact]
    public void No_type_is_both_allowed_and_denied_by_its_own_list()
    {
        Assert.DoesNotContain(ItemNameTypes.Allowed, type => ItemNameTypes.Denied.Contains(type, StringComparer.OrdinalIgnoreCase));
    }
}

public sealed class ExtraImageTests : IAsyncLifetime
{
    private readonly TestCatalog _catalog = new();
    private readonly FakeWeb _web = new();
    private readonly string _imageDirectory = Path.Combine(Path.GetTempPath(), "tth-clean-" + Guid.NewGuid().ToString("N"));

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

    private static string Url(string id, string version = "") => $"https://assets.test/{id}-512{version}.webp";

    /// <summary>Feed entries: id, wiki title, type name, clean picture link (null: none), default preset.</summary>
    private static string Feed(params (string Id, string Title, string? Link, string? Preset, bool IsPreset)[] items)
    {
        var entries = items.ToDictionary(
            item => item.Id,
            item => (object)new Dictionary<string, object?>
            {
                ["types"] = item.IsPreset ? new[] { "preset" } : new[] { "mods" },
                ["wikiLink"] = "https://escapefromtarkov.fandom.com/wiki/" + Uri.EscapeDataString(item.Title.Replace(' ', '_')),
                ["gridImageLink"] = $"https://assets.test/{item.Id}-grid-image.webp",
                ["image512pxLink"] = item.Link,
                ["properties"] = item.Preset is null ? null : new { defaultPreset = item.Preset }
            });
        return JsonSerializer.Serialize(new { data = new { items = entries } });
    }

    private (CatalogItem Item, string Id) AddItem(string type, string name, string id)
    {
        var item = _catalog.Add(type, name);
        item.GameItemId = id;
        return (item, id);
    }

    private ExtraImageSync CreateSync() => new(
        new TarkovFeedSource(_web), _catalog, _web, new ImageStore(_imageDirectory), NullLogger<ExtraImageSync>.Instance);

    private async Task<ExtraImage?> ReloadAsync(long pageId)
    {
        await using var db = _catalog.CreateDbContext();
        return await db.ExtraImages.AsNoTracking().SingleOrDefaultAsync(image => image.Key == $"clean:{pageId}");
    }

    private bool HasFile(string name) => File.Exists(Path.Combine(_imageDirectory, name));

    [Fact]
    public async Task Only_active_items_of_allowed_types_get_a_clean_picture()
    {
        var lighter = AddItem("Household item", "Zibbo lighter", "a");
        var rail = AddItem("Mount", "Dovetail mount", "b");
        var named = AddItem("Household item", "Rail cleaner", "c");
        var inactive = AddItem("Household item", "Old lighter", "d");
        inactive.Item.IsActive = false;
        _web.FeedJson = Feed(("a", "Zibbo lighter", Url("a"), null, false), ("b", "Dovetail mount", Url("b"), null, false),
            ("c", "Rail cleaner", Url("c"), null, false), ("d", "Old lighter", Url("d"), null, false));
        await _catalog.SaveAsync(CancellationToken.None);

        var result = await CreateSync().SyncAsync(CancellationToken.None);

        Assert.Equal(1, result.Downloaded);
        var row = await ReloadAsync(lighter.Item.PageId);
        Assert.Equal(Url("a"), row!.SourceUrl);
        Assert.Equal($"images/{lighter.Item.PageId}-clean.webp", row.StorageKey);
        Assert.True(HasFile($"{lighter.Item.PageId}-clean.webp"));
        Assert.Null(await ReloadAsync(rail.Item.PageId));
        Assert.Null(await ReloadAsync(named.Item.PageId));
        Assert.Null(await ReloadAsync(inactive.Item.PageId));
    }

    [Fact]
    public async Task A_weapon_uses_the_clean_picture_of_its_default_preset()
    {
        var gun = AddItem("Pistol", "Glock 17", "gun");
        _web.FeedJson = Feed(("gun", "Glock 17", Url("gun"), "preset", false), ("preset", "Glock 17", Url("preset"), null, true));
        await _catalog.SaveAsync(CancellationToken.None);

        await CreateSync().SyncAsync(CancellationToken.None);

        Assert.Equal(Url("preset"), (await ReloadAsync(gun.Item.PageId))!.SourceUrl);
    }

    [Fact]
    public async Task Nothing_is_downloaded_again_until_the_url_changes()
    {
        var item = AddItem("Food", "Canned beef", "a");
        _web.FeedJson = Feed(("a", "Canned beef", Url("a"), null, false));
        await _catalog.SaveAsync(CancellationToken.None);
        await CreateSync().SyncAsync(CancellationToken.None);
        Assert.Equal(1, _web.ImageDownloads);

        var again = await CreateSync().SyncAsync(CancellationToken.None);
        Assert.Equal((1, 0), (again.Unchanged, again.Downloaded));
        Assert.Equal(1, _web.ImageDownloads);

        _web.FeedJson = Feed(("a", "Canned beef", Url("a", "-v2"), null, false));
        var changed = await CreateSync().SyncAsync(CancellationToken.None);
        Assert.Equal(1, changed.Downloaded);
        Assert.Equal(2, _web.ImageDownloads);
        Assert.Equal(Url("a", "-v2"), (await ReloadAsync(item.Item.PageId))!.SourceUrl);

        // A deleted file is fetched again.
        File.Delete(Path.Combine(_imageDirectory, $"{item.Item.PageId}-clean.webp"));
        Assert.Equal(1, (await CreateSync().SyncAsync(CancellationToken.None)).Downloaded);
        Assert.True(HasFile($"{item.Item.PageId}-clean.webp"));
    }

    [Fact]
    public async Task A_failed_download_keeps_the_old_file_and_is_retried_at_the_next_sync()
    {
        var item = AddItem("Food", "Canned beef", "a");
        _web.FeedJson = Feed(("a", "Canned beef", Url("a"), null, false));
        await _catalog.SaveAsync(CancellationToken.None);
        await CreateSync().SyncAsync(CancellationToken.None);
        var path = Path.Combine(_imageDirectory, $"{item.Item.PageId}-clean.webp");
        var before = await File.ReadAllBytesAsync(path);

        _web.FeedJson = Feed(("a", "Canned beef", Url("a", "-v2"), null, false));
        _web.FailingUrls.Add(Url("a", "-v2"));
        var failed = await CreateSync().SyncAsync(CancellationToken.None);

        Assert.Equal((0, 1), (failed.Downloaded, failed.DownloadsFailed));
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        Assert.Equal(Url("a"), (await ReloadAsync(item.Item.PageId))!.SourceUrl);

        _web.FailingUrls.Clear();
        Assert.Equal(1, (await CreateSync().SyncAsync(CancellationToken.None)).Downloaded);
        Assert.Equal(Url("a", "-v2"), (await ReloadAsync(item.Item.PageId))!.SourceUrl);
    }

    [Fact]
    public async Task An_unavailable_feed_changes_nothing()
    {
        AddItem("Food", "Canned beef", "a");
        _web.FeedFails = true;
        await _catalog.SaveAsync(CancellationToken.None);

        var result = await CreateSync().SyncAsync(CancellationToken.None);

        Assert.True(result.Skipped);
        Assert.Empty(Directory.GetFiles(_imageDirectory));
    }
}
