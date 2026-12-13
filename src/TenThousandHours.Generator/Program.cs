using TenThousandHours.Configuration;
using TenThousandHours.Data;
using TenThousandHours.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

const string usage = "Usage: dotnet run -- <import|sync|prices|sample [count]>";

if (args.Length == 0 || !IsKnownCommand(args[0]))
{
    Console.Error.WriteLine(usage);
    return 2;
}

var command = args[0];
var builder = Host.CreateApplicationBuilder(args.Skip(1).ToArray());

var databasePathSetting = builder.Configuration["Catalog:DatabasePath"]
    ?? Path.Combine("App_Data", "10000Hours.db");
var databasePath = Path.GetFullPath(databasePathSetting, builder.Environment.ContentRootPath);
Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);

builder.Services.AddDbContextFactory<CatalogDbContext>(options =>
    options.UseSqlite($"Data Source={databasePath}"));
builder.Services.AddOptions<WikiSyncOptions>()
    .Bind(builder.Configuration.GetSection("WikiSync"))
    .Validate(options => Uri.TryCreate(options.ApiUrl, UriKind.Absolute, out _),
        "WikiSync:ApiUrl must be an absolute URL.")
    .Validate(options => options.DailyRunHourUtc is >= 0 and <= 23,
        "WikiSync:DailyRunHourUtc must be between 0 and 23.");
builder.Services.AddHttpClient("tarkov-wiki", (serviceProvider, client) =>
{
    var options = serviceProvider.GetRequiredService<IOptions<WikiSyncOptions>>().Value;
    client.BaseAddress = new Uri(options.ApiUrl);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("10000Hours/1.0 (+https://10000hours.meme)");
    client.Timeout = TimeSpan.FromSeconds(60);
});
builder.Services.AddHttpClient("tarkov-price-data", client =>
{
    client.BaseAddress = new Uri("https://json.tarkov.dev/");
    client.DefaultRequestHeaders.UserAgent.ParseAdd("10000Hours/1.0 (+https://10000hours.meme)");
    client.Timeout = TimeSpan.FromSeconds(120);
});
builder.Services.AddSingleton<WikiRecentChangesClient>();
builder.Services.AddSingleton<WikiChangeMonitor>();
builder.Services.AddSingleton<WikiCatalogApiClient>();
builder.Services.AddSingleton<TarkovTraderPriceSyncClient>();
builder.Services.AddSingleton<WikiCatalogImporter>();
builder.Services.AddSingleton<QuizQuestionGenerator>();
builder.Services.AddSingleton<CatalogSyncJob>();

using var host = builder.Build();
var logger = host.Services.GetRequiredService<ILogger<CatalogSyncJob>>();

try
{
    await using (var scope = host.Services.CreateAsyncScope())
    {
        var dbContextFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<CatalogDbContext>>();
        await using var dbContext = await dbContextFactory.CreateDbContextAsync();
        await dbContext.Database.MigrateAsync();
    }

    var job = host.Services.GetRequiredService<CatalogSyncJob>();
    switch (command)
    {
        case "import":
            await job.ImportAsync(CancellationToken.None);
            break;
        case "sync":
            await job.SyncAsync(CancellationToken.None);
            break;
        case "sample":
            await PrintSampleAsync(host.Services.GetRequiredService<QuizQuestionGenerator>(), args);
            break;
        case "prices":
            await job.SyncPricesAsync(CancellationToken.None);
            break;
    }

    return 0;
}
catch (Exception exception)
{
    logger.LogError(exception, "The '{Command}' command failed.", command);
    return 1;
}

static bool IsKnownCommand(string value) =>
    value is "import" or "sync" or "prices" or "sample";

// Debug command: prints generated questions for consecutive rounds so a human can check they read well.
static async Task PrintSampleAsync(QuizQuestionGenerator generator, string[] args)
{
    var count = args.Length > 1 && int.TryParse(args[1], out var parsed) && parsed > 0 ? parsed : 50;
    var firstRound = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 20;
    for (var index = 0; index < count; index++)
    {
        var round = firstRound + index;
        var question = await generator.GenerateAsync("escape-from-tarkov", round);
        if (question is null)
        {
            Console.WriteLine($"#{index + 1} (round {round}): no question");
            continue;
        }

        Console.WriteLine($"#{index + 1} (round {round}) {question.Question}"
            + (question.QuestionItemPageId is { } pageId ? $"  [image of page {pageId}]" : string.Empty));
        for (var answer = 0; answer < question.Answers.Count; answer++)
        {
            var option = question.Answers[answer];
            Console.WriteLine($"    {(char)('A' + answer)}) {option.Label}"
                + (option.RevealDetail is null ? string.Empty : $"   ({option.RevealDetail})")
                + (answer == question.CorrectAnswerIndex ? "   <== correct" : string.Empty));
        }
    }
}
