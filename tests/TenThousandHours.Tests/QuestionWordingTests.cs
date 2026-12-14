using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TenThousandHours.Data;
using TenThousandHours.Questions;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

/// <summary>The "Question wording" rules of the rework plan (T27).</summary>
public sealed class QuestionWordingTests : IAsyncLifetime
{
    private const string TwoPriceName = "Zebra Medkit";
    private const string SamePriceName = "Quokka Case";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"tth-wording-{Guid.NewGuid():N}.db");
    private IDbContextFactory<CatalogDbContext> _factory = null!;
    private IReadOnlyList<GeneratedQuizQuestion> _questions = [];

    public async ValueTask InitializeAsync()
    {
        _factory = new TestFactory(_dbPath);
        await using var db = await _factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();

        db.StatCategories.AddRange(
            new StatCategory { Key = "type", DisplayName = "Type", ValueKind = "text", ComparisonMode = "none" },
            new StatCategory { Key = "weight", DisplayName = "Weight", CanonicalUnit = "kg" },
            new StatCategory { Key = "accuracy", DisplayName = "Accuracy" },
            new StatCategory { Key = "checkaccuracy", DisplayName = "Check accuracy" },
            new StatCategory { Key = "h_bleed_chance", DisplayName = "H bleed chance", CanonicalUnit = "%" },
            new StatCategory { Key = "l_bleed_chance", DisplayName = "L bleed chance", CanonicalUnit = "%" },
            new StatCategory { Key = "vendor_price", DisplayName = "Vendor price" },
            new StatCategory { Key = "trader_buy_price", DisplayName = "Trader buy price" },
            new StatCategory { Key = "caliber", DisplayName = "Caliber", ValueKind = "text", ComparisonMode = "none" });

        var calibers = new[] { "5.56x45mm", "7.62x39mm", "9x19mm", "12/70", "5.45x39mm" };
        // At least 30 items, the smallest pool a trader gets in "trader-buys" (T24).
        for (var i = 1; i <= 40; i++)
        {
            var name = i == 1 ? TwoPriceName : i == 2 ? SamePriceName : $"Gadget {i}";
            var item = new CatalogItem
            {
                PageId = i,
                SourcePage = new WikiSourcePage { PageId = i, Title = name, EntityKind = "item" },
                Name = name,
                CategoryKey = "weapon",
                IsActive = true
            };
            db.CatalogItems.Add(item);
            AddType(db, item, "Assault rifle");
            AddStat(db, item, "weight", i * 0.37, "kg");
            AddStat(db, item, "accuracy", 40 + i, null);
            AddStat(db, item, "checkaccuracy", 50 + i, null);
            db.ItemStats.Add(new ItemStat
            {
                Item = item,
                StatCategoryKey = "caliber",
                TextValue = calibers[i % calibers.Length],
                OriginalValue = calibers[i % calibers.Length]
            });

            // Buy from Mechanic: level 1, plus level 2 for some items. Item 1 changes price, item 2 does not.
            AddTrader(db, item, "trader_buy_price", "buy-from-trader", 1, 10_000 * i + 5_000);
            if (i == 1)
            {
                AddTrader(db, item, "trader_buy_price", "buy-from-trader", 2, 94_520);
            }
            else if (i == 2)
            {
                AddTrader(db, item, "trader_buy_price", "buy-from-trader", 2, 10_000 * i + 5_000);
            }

            AddTrader(db, item, "vendor_price", "sell-to-trader", null, 3_000 * i);
        }

        for (var i = 101; i <= 116; i++)
        {
            var round = new CatalogItem
            {
                PageId = i,
                SourcePage = new WikiSourcePage { PageId = i, Title = $"Cartridge {i}", EntityKind = "item" },
                Name = $"Cartridge {i}",
                CategoryKey = "ammunition",
                IsActive = true
            };
            db.CatalogItems.Add(round);
            AddType(db, round, "Round");
            AddStat(db, round, "accuracy", i, null);
            AddStat(db, round, "checkaccuracy", i, null);
            AddStat(db, round, "h_bleed_chance", i - 90, "%");
            AddStat(db, round, "l_bleed_chance", i - 95, "%");
        }

        await db.SaveChangesAsync();

        var generator = TestCatalog.CreateGenerator(_factory);
        var questions = new List<GeneratedQuizQuestion>();
        for (long round = 100_000; round < 104_000; round++)
        {
            var question = await generator.GenerateAsync("escape-from-tarkov", round, TestContext.Current.CancellationToken);
            if (question is not null)
            {
                questions.Add(question);
            }
        }

        _questions = questions;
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

    private static void AddType(CatalogDbContext db, CatalogItem item, string type) =>
        db.ItemStats.Add(new ItemStat { Item = item, StatCategoryKey = "type", TextValue = type });

    private static void AddStat(CatalogDbContext db, CatalogItem item, string key, double value, string? unit) =>
        db.ItemStats.Add(new ItemStat
        {
            Item = item,
            StatCategoryKey = key,
            NumericValue = value,
            Unit = unit,
            OriginalValue = value.ToString(System.Globalization.CultureInfo.InvariantCulture)
        });

    private static void AddTrader(CatalogDbContext db, CatalogItem item, string key, string direction, int? level, double price)
    {
        var levelKey = level?.ToString() ?? "any";
        db.ItemStats.Add(new ItemStat
        {
            Item = item,
            StatCategoryKey = key,
            NumericValue = price,
            Unit = "RUB",
            ContextKey = $"trader:mech:{direction}:RUB:level:{levelKey}",
            ContextJson = JsonSerializer.Serialize(new { traderId = "mech", traderName = "Mechanic", traderLevel = level }),
            OriginalValue = $"{price} RUB"
        });
    }

    [Fact]
    public void Trader_questions_use_exactly_the_agreed_texts()
    {
        var texts = _questions.Select(question => question.Question).ToHashSet();
        string[] expected =
        [
            "How much does this cost from Mechanic?",
            "How much can you sell this to Mechanic for?",
            "What's the most expensive item from Mechanic?",
            "What's the cheapest item from Mechanic?",
            "What's the most expensive item to sell to Mechanic?",
            "What's the cheapest item to sell to Mechanic?"
        ];
        foreach (var text in expected)
        {
            Assert.Contains(text, texts);
        }

        Assert.DoesNotContain(texts, text => text.Contains("charge") || text.Contains("pay the"));
        Assert.DoesNotContain(texts, text => text.Contains("Mechanic") && !expected.Contains(text));
    }

    [Fact]
    public void No_question_shows_a_loyalty_level()
    {
        Assert.DoesNotContain(_questions, question => question.Question.Contains("(level", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void No_question_asks_about_accuracy()
    {
        Assert.DoesNotContain(_questions, question => question.Question.Contains("accuracy", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Bleed_chances_are_spelled_out_in_questions_and_details()
    {
        var bleed = _questions.Where(question => question.Question.Contains("bleed")).ToArray();
        Assert.NotEmpty(bleed);
        Assert.All(bleed, question => Assert.Matches(@"(heavy|light) bleed chance", question.Question));
        Assert.Contains(_questions, question => question.Question.Contains("heavy bleed chance"));
        Assert.Contains(_questions, question => question.Question.Contains("light bleed chance"));

        var texts = _questions
            .SelectMany(question => question.Answers.Select(answer => answer.RevealDetail).Append(question.Question))
            .OfType<string>();
        Assert.DoesNotContain(texts, text => Regex.IsMatch(text, @"\b[hl] bleed", RegexOptions.IgnoreCase));
        Assert.Contains(_questions.SelectMany(question => question.Answers), answer =>
            answer.RevealDetail is { } detail && detail.StartsWith("Heavy bleed chance: "));
    }

    [Fact]
    public void An_item_with_two_prices_at_one_trader_is_left_out_of_that_traders_buy_questions()
    {
        var buyValue = _questions.Where(question => question.Question == "How much does this cost from Mechanic?").ToArray();
        Assert.NotEmpty(buyValue);
        Assert.DoesNotContain(buyValue, question => question.ItemName == TwoPriceName);

        var buyCompare = _questions.Where(question => question.Question.EndsWith("item from Mechanic?")).ToArray();
        Assert.NotEmpty(buyCompare);
        Assert.DoesNotContain(buyCompare, question => question.Answers.Any(answer => answer.Label == TwoPriceName));
    }

    [Fact]
    public void The_same_price_at_two_levels_is_fine()
    {
        Assert.Contains(_questions, question =>
            question.Question == "How much does this cost from Mechanic?" && question.ItemName == SamePriceName);
    }

    [Fact]
    public void Single_item_questions_carry_the_item_name_and_comparisons_do_not()
    {
        var withImageOrValue = _questions.Where(question => question.Question.Contains("this")).ToArray();
        Assert.NotEmpty(withImageOrValue);
        Assert.All(withImageOrValue, question => Assert.False(string.IsNullOrWhiteSpace(question.ItemName)));
        Assert.Contains(_questions, question => question.Question == "What caliber is this?" && question.ItemName is not null);
        Assert.Contains(_questions, question => question.Question == "What is the weight of this assault rifle?");

        var comparisons = _questions.Where(question => !question.Question.Contains("this")).ToArray();
        Assert.NotEmpty(comparisons);
        Assert.All(comparisons, question => Assert.Null(question.ItemName));
    }

    [Fact]
    public void No_question_contains_its_own_item_name()
    {
        foreach (var question in _questions.Where(question => question.ItemName is not null))
        {
            Assert.DoesNotContain(question.ItemName!, question.Question, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void The_hour_file_has_item_name_filled_and_null()
    {
        var filled = _questions.First(question => question.ItemName is not null);
        var unnamed = _questions.First(question => question.ItemName is null);
        var questions = new List<GeneratedQuizQuestion?> { filled, unnamed, null };
        while (questions.Count < RoundExporter.RoundsPerHour)
        {
            questions.Add(null);
        }

        var hour = new DateTime(2026, 12, 15, 6, 0, 0, DateTimeKind.Utc);
        var json = RoundExporter.SerializeHourFile(
            RoundExporter.BuildHourFile(hour, questions, new Dictionary<long, string>()));
        using var document = JsonDocument.Parse(json);
        var rounds = document.RootElement.GetProperty("rounds");
        Assert.Equal(filled.ItemName, rounds[0].GetProperty("itemName").GetString());
        Assert.Equal(JsonValueKind.Null, rounds[1].GetProperty("itemName").ValueKind);
        Assert.Equal(JsonValueKind.Null, rounds[2].GetProperty("itemName").ValueKind);
    }

    private sealed class TestFactory(string path) : IDbContextFactory<CatalogDbContext>
    {
        public CatalogDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<CatalogDbContext>().UseSqlite($"Data Source={path}").Options);
    }
}
