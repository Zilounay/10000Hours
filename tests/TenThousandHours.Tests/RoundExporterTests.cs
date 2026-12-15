using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TenThousandHours.Data;
using TenThousandHours.Questions;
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

    // ---- T43: recipe and picture keys ----

    private const string CraftText = "What do these components craft into at the Workbench?";

    /// <summary>Exports one hour made only by <paramref name="kind"/> and returns its rounds as raw JSON.</summary>
    private async Task<JsonElement[]> ExportRawAsync(string name, QuestionKind kind, ListLogger? logger = null, int hours = 1)
    {
        var generator = TestCatalog.CreateGenerator(
            _factory,
            new Dictionary<string, int> { ["ammo"] = 1 },
            [new FakeSource("ammo", new QuestionGroup("g", [kind]))]);
        var exporter = new RoundExporter(generator, _factory, (ILogger<RoundExporter>?)logger ?? NullLogger<RoundExporter>.Instance);
        var hour = new DateTime(2026, 12, 14, 6, 0, 0, DateTimeKind.Utc);
        await exporter.ExportAsync(
            Path.Combine(_root, name), ImageDir, Now, hour, hour.AddHours(hours), null, TestContext.Current.CancellationToken);

        var rounds = new List<JsonElement>();
        for (var index = 0; index < hours; index++)
        {
            var path = Path.Combine(_root, name, "rounds", "escape-from-tarkov", RoundExporter.HourFileName(hour.AddHours(index)));
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
            rounds.AddRange(document.RootElement.GetProperty("rounds").EnumerateArray().Select(round => round.Clone()));
        }

        return rounds.ToArray();
    }

    private static QuestionKind CraftKind(int poolSize = 400) =>
        QuestionKind.Create(
            "craft-into",
            Enumerable.Range(1, poolSize),
            subject => subject.ToString(System.Globalization.CultureInfo.InvariantCulture),
            (subject, _) => new GeneratedQuizQuestion(
                CraftText,
                [new("Item 1", 1), new("Item 2", 2), new("Item 3", 3), new("This is not a valid craft")],
                0,
                // A recipe question has no picture and no item name in the hour file, whatever the source says.
                QuestionItemPageId: 4,
                ItemName: "Item 4",
                Recipe:
                [
                    new RecipePart("Item 5", 2, 5, false),
                    new RecipePart("Item 20", 1, 20, true),
                    new RecipePart($"Part {subject}", subject % 3 + 1, null, false)
                ]));

    [Fact]
    public async Task A_recipe_is_written_with_counts_tools_and_image_paths()
    {
        var rounds = await ExportRawAsync("recipe", CraftKind());

        Assert.All(rounds, round =>
        {
            Assert.Equal(CraftText, round.GetProperty("question").GetString());
            Assert.Equal(JsonValueKind.Null, round.GetProperty("image").ValueKind);
            Assert.Equal(JsonValueKind.Null, round.GetProperty("itemName").ValueKind);
            var recipe = round.GetProperty("recipe").EnumerateArray().ToArray();
            Assert.Equal(3, recipe.Length);
            Assert.Equal(["label", "count", "image", "tool"], recipe[0].EnumerateObject().Select(property => property.Name));

            Assert.Equal("Item 5", recipe[0].GetProperty("label").GetString());
            Assert.Equal(2, recipe[0].GetProperty("count").GetInt32());
            Assert.Matches(@"^images/5\.png\?v=[0-9a-f]{8}$", recipe[0].GetProperty("image").GetString());
            Assert.False(recipe[0].GetProperty("tool").GetBoolean());

            // Page 20 has no picture: the part keeps its label and has none.
            Assert.Equal(JsonValueKind.Null, recipe[1].GetProperty("image").ValueKind);
            Assert.True(recipe[1].GetProperty("tool").GetBoolean());
            Assert.StartsWith("Part ", recipe[2].GetProperty("label").GetString());

            var answers = round.GetProperty("answers").EnumerateArray().ToArray();
            Assert.Equal("This is not a valid craft", answers[3].GetProperty("label").GetString());
            Assert.Equal(JsonValueKind.Null, answers[3].GetProperty("image").ValueKind);
        });
        Assert.True(File.Exists(Path.Combine(_root, "recipe", "images", "5.png")));
        Assert.False(File.Exists(Path.Combine(_root, "recipe", "images", "4.png")));

        // Same text and no item name every round: only the recipe tells the questions apart, so all 180 are different.
        Assert.Equal(180, rounds.Select(round => round.GetProperty("recipe").GetRawText()).Distinct().Count());
    }

    [Fact]
    public async Task Rounds_without_a_recipe_have_no_recipe_field()
    {
        var hour = new DateTime(2026, 12, 14, 6, 0, 0, DateTimeKind.Utc);
        await ExportAsync("plain", hour, hour.AddHours(1));
        var path = Path.Combine(_root, "plain", "rounds", "escape-from-tarkov", RoundExporter.HourFileName(hour));
        var json = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);

        Assert.DoesNotContain("recipe", json, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(json);
        Assert.All(
            document.RootElement.GetProperty("rounds").EnumerateArray(),
            round => Assert.False(round.TryGetProperty("recipe", out _)));
    }

    [Fact]
    public void An_hour_without_recipes_is_serialized_exactly_as_before()
    {
        var file = new HourFile(
            1,
            "escape-from-tarkov",
            "2026-12-14T06:00:00Z",
            20,
            15,
            [
                new HourFileRound(1, "Q?", "images/1.png?v=0123abcd", [new HourFileAnswer("a", null, null)], 0, "Item", "ammo"),
                new HourFileRound(2, null, null, null, null)
            ]);

        Assert.Equal(
            """{"version":1,"game":"escape-from-tarkov","hourStartUtc":"2026-12-14T06:00:00Z","roundSeconds":20,"questionSeconds":15,"rounds":[{"round":1,"question":"Q?","image":"images/1.png?v=0123abcd","answers":[{"label":"a","image":null,"detail":null}],"correct":0,"itemName":"Item","category":"ammo"},{"round":2,"question":null,"image":null,"answers":null,"correct":null,"itemName":null,"category":null}]}""",
            RoundExporter.SerializeHourFile(file));
    }

    [Fact]
    public async Task Picture_keys_get_clean_image_paths_and_a_missing_one_is_null_with_one_warning()
    {
        await File.WriteAllBytesAsync(Path.Combine(ImageDir, "1-clean.webp"), [7, 7, 7], TestContext.Current.CancellationToken);
        await using (var db = await _factory.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            db.ExtraImages.AddRange(
                new ExtraImage { Key = "clean:1", StorageKey = "images/1-clean.webp" },
                // Recorded, but the file is gone.
                new ExtraImage { Key = "clean:2", StorageKey = "images/2-clean.webp" });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // clean:3 has no row at all. Each subject uses one of the three keys.
        var kind = QuestionKind.Create(
            "name-this",
            Enumerable.Range(0, 400),
            subject => subject.ToString(System.Globalization.CultureInfo.InvariantCulture),
            // The text differs per subject only so that the three keys fill two hours.
            (subject, _) => new GeneratedQuizQuestion(
                $"What is this item called? ({subject})",
                [new("A", 1, ImageKey: "clean:1"), new("B", 2), new("C", ImageKey: "clean:3"), new("D")],
                0,
                QuestionItemPageId: subject % 3 + 1,
                QuestionImageKey: $"clean:{subject % 3 + 1}"));
        var logger = new ListLogger();

        var rounds = await ExportRawAsync("clean", kind, logger, hours: 2);

        var images = rounds.Select(round => round.GetProperty("image").GetString()).ToArray();
        var cleanPath = Assert.Single(images.OfType<string>().Distinct());
        Assert.Matches(@"^images/1-clean\.webp\?v=[0-9a-f]{8}$", cleanPath);
        // A missing clean picture is never replaced by the tile, which prints the item's short name.
        Assert.Contains(null, images);
        Assert.DoesNotContain(images, image => image is not null && !image.Contains("-clean.webp", StringComparison.Ordinal));
        Assert.All(rounds, round =>
        {
            var answers = round.GetProperty("answers").EnumerateArray().ToArray();
            Assert.Equal(cleanPath, answers[0].GetProperty("image").GetString());
            Assert.Matches(@"^images/2\.png\?v=[0-9a-f]{8}$", answers[1].GetProperty("image").GetString());
            Assert.Equal(JsonValueKind.Null, answers[2].GetProperty("image").ValueKind);
            Assert.Equal(JsonValueKind.Null, answers[3].GetProperty("image").ValueKind);
        });
        Assert.True(File.Exists(Path.Combine(_root, "clean", "images", "1-clean.webp")));
        Assert.False(File.Exists(Path.Combine(_root, "clean", "images", "1.png")));

        // One warning per missing picture for the whole export (two hours), none for the one that exists.
        var warnings = logger.Messages.Where(message => message.Level == LogLevel.Warning).Select(message => message.Text).ToArray();
        Assert.Single(warnings, warning => warning.Contains("clean:2", StringComparison.Ordinal));
        Assert.Single(warnings, warning => warning.Contains("clean:3", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, warning => warning.Contains("clean:1", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_the_pictures_that_the_hour_file_shows_are_resolved()
    {
        GeneratedQuizQuestion?[] questions =
        [
            null,
            new("Q", [new("a", 1), new("b", 2, ImageKey: "clean:2")], 0, QuestionItemPageId: 3),
            new("Q", [new("c", 4)], 0, QuestionItemPageId: 5, QuestionImageKey: "clean:5"),
            new("Q", [new("d")], 0, QuestionItemPageId: 6, Recipe: [new RecipePart("e", 1, 7, false), new RecipePart("f", 1, null, true)])
        ];

        var (pageIds, keys) = RoundExporter.ImagesUsedBy(questions);

        Assert.Equal([1L, 3, 4, 7], pageIds.Order());
        Assert.Equal(["clean:2", "clean:5"], keys.Order(StringComparer.Ordinal));
    }

    private sealed class FakeSource(string category, params QuestionGroup[] groups) : IQuestionSource
    {
        public string Category => category;

        public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) => groups;
    }

    private sealed class ListLogger : ILogger<RoundExporter>
    {
        public List<(LogLevel Level, string Text)> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add((logLevel, formatter(state, exception)));
    }

    private sealed class TestFactory(string path) : IDbContextFactory<CatalogDbContext>
    {
        public CatalogDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<CatalogDbContext>().UseSqlite($"Data Source={path}").Options);
    }
}
