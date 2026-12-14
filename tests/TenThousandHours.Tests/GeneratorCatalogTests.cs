using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TenThousandHours.Data;
using TenThousandHours.Questions;
using Xunit;

namespace TenThousandHours.Tests;

public sealed class GeneratorCatalogTests : IAsyncLifetime
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"tth-test-{Guid.NewGuid():N}.db");
    private IDbContextFactory<CatalogDbContext> _factory = null!;

    public async ValueTask InitializeAsync()
    {
        _factory = new TestFactory(_dbPath);
        await using var db = await _factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();

        db.StatCategories.AddRange(
            new StatCategory { Key = "weight", DisplayName = "Weight", CanonicalUnit = "kg" },
            new StatCategory { Key = "damage", DisplayName = "Damage" },
            new StatCategory { Key = "type", DisplayName = "Type", ValueKind = "text", ComparisonMode = "none" },
            new StatCategory { Key = "caliber", DisplayName = "Caliber", ValueKind = "text", ComparisonMode = "none" });

        for (var i = 1; i <= 30; i++)
        {
            var item = new CatalogItem
            {
                PageId = i,
                SourcePage = new WikiSourcePage { PageId = i, Title = $"Item {i} 9x19 pistol", EntityKind = "weapon" },
                Name = $"Item {i} 9x19 pistol",
                CategoryKey = "weapon",
                IsActive = i <= 25
            };
            db.CatalogItems.Add(item);
            db.ItemStats.Add(new ItemStat { Item = item, StatCategoryKey = "type", TextValue = "Round" });
            db.ItemStats.Add(new ItemStat
            {
                Item = item,
                StatCategoryKey = "weight",
                NumericValue = i * 0.37,
                Unit = "kg",
                OriginalValue = $"{i * 0.37} kg"
            });
            db.ItemStats.Add(new ItemStat
            {
                Item = item,
                StatCategoryKey = "damage",
                NumericValue = 20 + i * 3,
                OriginalValue = $"{20 + i * 3}"
            });
        }

        await db.SaveChangesAsync();
    }

    public ValueTask DisposeAsync()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var path in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            try { File.Delete(path); } catch (IOException) { }
        }

        return ValueTask.CompletedTask;
    }

    private static string Serialize(GeneratedQuizQuestion? question) => JsonSerializer.Serialize(question);

    [Fact]
    public async Task Same_seed_and_catalog_give_identical_questions()
    {
        var first = TestCatalog.CreateGenerator(_factory);
        var second = TestCatalog.CreateGenerator(_factory);

        var generated = 0;
        for (long round = 89_000_000; round < 89_000_150; round++)
        {
            var a = await first.GenerateAsync("escape-from-tarkov", round, TestContext.Current.CancellationToken);
            var b = await second.GenerateAsync("escape-from-tarkov", round, TestContext.Current.CancellationToken);
            Assert.Equal(Serialize(a), Serialize(b));
            if (a is not null)
            {
                generated++;
                Assert.Equal(4, a.Answers.Count);
                Assert.InRange(a.CorrectAnswerIndex, 0, 3);
            }
        }

        Assert.True(generated > 100);
    }

    [Fact]
    public async Task Different_rounds_give_different_questions()
    {
        var generator = TestCatalog.CreateGenerator(_factory);
        var seen = new HashSet<string>();
        for (long round = 1; round <= 50; round++)
        {
            seen.Add(Serialize(await generator.GenerateAsync("escape-from-tarkov", round, TestContext.Current.CancellationToken)));
        }

        Assert.True(seen.Count > 10);
    }

    [Fact]
    public async Task Inactive_items_never_appear_in_questions()
    {
        var generator = TestCatalog.CreateGenerator(_factory);
        for (long round = 0; round < 300; round++)
        {
            var question = await generator.GenerateAsync("escape-from-tarkov", round, TestContext.Current.CancellationToken);
            if (question is null)
            {
                continue;
            }

            foreach (var answer in question.Answers)
            {
                for (var i = 26; i <= 30; i++)
                {
                    Assert.DoesNotContain($"Item {i} ", answer.Label + " ");
                }
            }

            Assert.True(question.QuestionItemPageId is null or <= 25);
        }
    }

    private sealed class TestFactory(string path) : IDbContextFactory<CatalogDbContext>
    {
        public CatalogDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<CatalogDbContext>().UseSqlite($"Data Source={path}").Options);
    }
}
