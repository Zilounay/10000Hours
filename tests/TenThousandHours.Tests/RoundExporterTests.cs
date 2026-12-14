using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TenThousandHours.Data;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

public sealed class RoundExporterTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 14, 5, 30, 0, DateTimeKind.Utc);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tth-export-{Guid.NewGuid():N}");
    private IDbContextFactory<CatalogDbContext> _factory = null!;
    private string DbPath => Path.Combine(_root, "test.db");
    private string ImageDir => Path.Combine(_root, "images-src");

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(ImageDir);
        _factory = new TestFactory(DbPath);
        await using var db = await _factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
        db.StatCategories.AddRange(
            new StatCategory { Key = "weight", DisplayName = "Weight", CanonicalUnit = "kg" },
            new StatCategory { Key = "damage", DisplayName = "Damage" },
            new StatCategory { Key = "type", DisplayName = "Type", ValueKind = "text", ComparisonMode = "none" });
        for (var i = 1; i <= 30; i++)
        {
            var item = new CatalogItem
            {
                PageId = i,
                SourcePage = new WikiSourcePage { PageId = i, Title = $"Item {i}", EntityKind = "weapon" },
                Name = $"Item {i}",
                CategoryKey = "weapon",
                ImageStorageKey = i <= 15 ? $"images/{i}.png" : null
            };
            if (i <= 15)
            {
                await File.WriteAllBytesAsync(Path.Combine(ImageDir, $"{i}.png"), [1, 2, 3, (byte)i]);
            }

            db.CatalogItems.Add(item);
            db.ItemStats.Add(new ItemStat { Item = item, StatCategoryKey = "type", TextValue = "Round" });
            db.ItemStats.Add(new ItemStat { Item = item, StatCategoryKey = "weight", NumericValue = i * 0.37, Unit = "kg", OriginalValue = $"{i * 0.37} kg" });
            db.ItemStats.Add(new ItemStat { Item = item, StatCategoryKey = "damage", NumericValue = 20 + i * 3, OriginalValue = $"{20 + i * 3}" });
        }

        await db.SaveChangesAsync();
    }

    public ValueTask DisposeAsync()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private RoundExporter CreateExporter() =>
        new(TestCatalog.CreateGenerator(_factory), _factory, NullLogger<RoundExporter>.Instance);

    private async Task<ExportResult> ExportAsync(string name, DateTime? from, DateTime? until, Manifest? manifest = null) =>
        await CreateExporter().ExportAsync(
            Path.Combine(_root, name), ImageDir, Now, from, until, manifest, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Hour_file_has_180_consecutive_rounds_starting_at_hour_start_over_20()
    {
        var hour = new DateTime(2026, 12, 14, 6, 0, 0, DateTimeKind.Utc);
        await ExportAsync("a", hour, hour.AddHours(1));

        var path = Path.Combine(_root, "a", "rounds", "escape-from-tarkov", "2026121406.json");
        var file = JsonSerializer.Deserialize<HourFile>(
            await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(file);
        Assert.Equal(1, file.Version);
        Assert.Equal("escape-from-tarkov", file.Game);
        Assert.Equal("2026-12-14T06:00:00Z", file.HourStartUtc);
        Assert.Equal(20, file.RoundSeconds);
        Assert.Equal(15, file.QuestionSeconds);
        Assert.Equal(180, file.Rounds.Count);
        var first = new DateTimeOffset(hour, TimeSpan.Zero).ToUnixTimeSeconds() / 20;
        Assert.Equal(first, file.Rounds[0].Round);
        for (var i = 0; i < 180; i++)
        {
            Assert.Equal(first + i, file.Rounds[i].Round);
        }

        var asked = file.Rounds.Where(r => r.Question is not null).ToArray();
        Assert.NotEmpty(asked);
        Assert.All(asked, r =>
        {
            Assert.Equal(4, r.Answers!.Count);
            Assert.InRange(r.Correct!.Value, 0, 3);
        });
        Assert.Contains(file.Rounds, r => r.Image is not null && r.Image.StartsWith("images/", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(_root, "a", "images", "1.png")) || Directory.GetFiles(Path.Combine(_root, "a", "images")).Length > 0);
    }

    [Fact]
    public async Task A_changed_image_gets_a_new_address_and_keeps_its_file_name()
    {
        var hour = new DateTime(2026, 12, 14, 6, 0, 0, DateTimeKind.Utc);
        var before = await ExportImagePathsAsync("before", hour);
        foreach (var file in Directory.GetFiles(ImageDir))
        {
            // Same length: only the content tells the pictures apart.
            var id = byte.Parse(Path.GetFileNameWithoutExtension(file), System.Globalization.CultureInfo.InvariantCulture);
            await File.WriteAllBytesAsync(file, [9, 9, 9, id], TestContext.Current.CancellationToken);
        }

        var after = await ExportImagePathsAsync("after", hour);

        Assert.NotEmpty(before);
        Assert.Equal(before.Select(path => path.Split('?')[0]), after.Select(path => path.Split('?')[0]));
        Assert.All(before.Zip(after), pair => Assert.NotEqual(pair.First, pair.Second));
        Assert.All(after, path =>
        {
            Assert.Matches(@"^images/\d+\.png\?v=[0-9a-f]{8}$", path);
            Assert.True(File.Exists(Path.Combine(_root, "after", path.Split('?')[0])));
        });
    }

    private async Task<string[]> ExportImagePathsAsync(string name, DateTime hour)
    {
        await ExportAsync(name, hour, hour.AddHours(1));
        var path = Path.Combine(_root, name, "rounds", "escape-from-tarkov", RoundExporter.HourFileName(hour));
        var file = RoundExporter.ParseHourFile(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken))!;
        return file.Rounds
            .SelectMany(round => (round.Answers ?? []).Select(answer => answer.Image).Append(round.Image))
            .OfType<string>()
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    [Fact]
    public async Task Output_is_byte_identical_across_runs_and_existing_hours_are_not_rewritten()
    {
        var from = new DateTime(2026, 12, 14, 6, 0, 0, DateTimeKind.Utc);
        var until = from.AddHours(2);
        await ExportAsync("a", from, until);
        await ExportAsync("b", from, until);

        var filesA = Directory.GetFiles(Path.Combine(_root, "a"), "*", SearchOption.AllDirectories).Order().ToArray();
        var filesB = Directory.GetFiles(Path.Combine(_root, "b"), "*", SearchOption.AllDirectories).Order().ToArray();
        Assert.Equal(
            filesA.Select(f => Path.GetRelativePath(Path.Combine(_root, "a"), f)),
            filesB.Select(f => Path.GetRelativePath(Path.Combine(_root, "b"), f)));
        for (var i = 0; i < filesA.Length; i++)
        {
            Assert.Equal(File.ReadAllBytes(filesA[i]), File.ReadAllBytes(filesB[i]));
        }

        var again = await ExportAsync("a", from, until);
        Assert.Equal(0, again.HoursWritten);
        Assert.Equal(2, again.HoursSkipped);
    }

    [Fact]
    public async Task Run_with_manifest_covering_the_range_writes_nothing()
    {
        var result = await ExportAsync("m", null, null);
        Assert.Equal(new DateTime(2026, 12, 15, 5, 0, 0, DateTimeKind.Utc), result.CoveredUntilUtc);
        Assert.Equal(23, result.HoursWritten); // 06:00 today .. 05:00 tomorrow

        var manifest = RoundExporter.ParseManifest(
            await File.ReadAllTextAsync(Path.Combine(_root, "m", "manifest.json"), TestContext.Current.CancellationToken));
        Assert.Equal(
            new DateTime(2026, 12, 15, 5, 0, 0, DateTimeKind.Utc),
            RoundExporter.ParseManifestCoveredUntil(manifest));

        var before = Directory.GetFiles(Path.Combine(_root, "m"), "*", SearchOption.AllDirectories).Length;
        var second = await ExportAsync("m", null, null, manifest);
        Assert.Null(second.CoveredUntilUtc);
        Assert.Equal(0, second.HoursWritten);
        Assert.Equal(before, Directory.GetFiles(Path.Combine(_root, "m"), "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void Range_defaults_and_clamps()
    {
        var now = new DateTime(2026, 12, 14, 5, 30, 0, DateTimeKind.Utc);
        var covered = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);

        // No manifest: next full hour .. floor(now + 24h).
        Assert.Equal(
            (new DateTime(2026, 12, 14, 6, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 15, 5, 0, 0, DateTimeKind.Utc)),
            RoundExporter.ResolveRange(now, null, null, null));

        // Manifest: from = coveredUntil.
        Assert.Equal(
            (covered, new DateTime(2026, 12, 15, 5, 0, 0, DateTimeKind.Utc)),
            RoundExporter.ResolveRange(now, null, null, covered));

        // Explicit --until is floored; from >= until means nothing to do.
        Assert.Equal(
            (covered, new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Utc)),
            RoundExporter.ResolveRange(now, null, new DateTime(2026, 12, 15, 2, 45, 0, DateTimeKind.Utc), covered));
        Assert.Null(RoundExporter.ResolveRange(now, null, new DateTime(2026, 12, 15, 0, 20, 0, DateTimeKind.Utc), covered));
        Assert.Null(RoundExporter.ResolveRange(now, null, null, new DateTime(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void Range_after_an_outage_starts_at_the_current_hour_not_at_coveredUntil()
    {
        var now = new DateTime(2026, 12, 14, 5, 30, 0, DateTimeKind.Utc);
        var oldCovered = new DateTime(2026, 12, 12, 3, 0, 0, DateTimeKind.Utc);

        Assert.Equal(
            (new DateTime(2026, 12, 14, 5, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 15, 5, 0, 0, DateTimeKind.Utc)),
            RoundExporter.ResolveRange(now, null, null, oldCovered));
        // An explicit --from is still honoured.
        Assert.Equal(
            (oldCovered, new DateTime(2026, 12, 15, 5, 0, 0, DateTimeKind.Utc)),
            RoundExporter.ResolveRange(now, oldCovered, null, oldCovered));
    }

    [Fact]
    public async Task Empty_catalog_fails_and_writes_nothing()
    {
        await using (var db = await _factory.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            db.ItemStats.RemoveRange(db.ItemStats);
            db.CatalogItems.RemoveRange(db.CatalogItems);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var outDir = Path.Combine(_root, "empty");
        await Assert.ThrowsAsync<EmptyCatalogException>(() => ExportAsync("empty", null, null));
        Assert.False(Directory.Exists(outDir) && Directory.GetFileSystemEntries(outDir).Length > 0);
    }

    private sealed class TestFactory(string path) : IDbContextFactory<CatalogDbContext>
    {
        public CatalogDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<CatalogDbContext>().UseSqlite($"Data Source={path}").Options);
    }
}
