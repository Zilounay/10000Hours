using TenThousandHours.Configuration;
using TenThousandHours.Data;
using TenThousandHours.Questions;
using TenThousandHours.Questions.Sources;
using TenThousandHours.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

const string usage = "Usage: dotnet run -- <import|sync|prices|quests|gamedata|popularity|images|sample [count] [--category <key>]|stats <dir>|export --out <dir> [--from <utc hour>] [--until <utc hour>] [--manifest <path or url>]|question <id> [--origin <url>]|name-candidates>";

if (args.Length == 0 || !IsKnownCommand(args[0]))
{
    Console.Error.WriteLine(usage);
    return 2;
}

// "Name this item" (T53): a malformed item-names.json stops every command.
ItemNameList itemNames;
try
{
    itemNames = ItemNameList.Load(Path.Combine(AppContext.BaseDirectory, ItemNameList.FileName));
}
catch (Exception exception) when (exception is InvalidDataException or IOException)
{
    Console.Error.WriteLine($"Could not read {ItemNameList.FileName}: {exception.Message}");
    return 1;
}

var command = args[0];
var builder = Host.CreateApplicationBuilder(args.Skip(1).ToArray());

// Only reads the published files: it needs no database, not even an empty one.
if (command == "question")
{
    return await RunQuestionAsync(args, builder.Configuration);
}

var databasePathSetting = builder.Configuration["Catalog:DatabasePath"]
    ?? Path.Combine("App_Data", "10000Hours.db");
var databasePath = Path.GetFullPath(databasePathSetting, builder.Environment.ContentRootPath);
Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);

builder.Services.AddDbContextFactory<CatalogDbContext>(options =>
    options.UseSqlite($"Data Source={databasePath}"));
builder.Services.AddOptions<WikiSyncOptions>()
    .Bind(builder.Configuration.GetSection("WikiSync"))
    .Validate(options => Uri.TryCreate(options.ApiUrl, UriKind.Absolute, out _),
        "WikiSync:ApiUrl must be an absolute URL.");
builder.Services.AddTransient<CountingHandler>();
builder.Services.ConfigureHttpClientDefaults(defaults => defaults.AddHttpMessageHandler<CountingHandler>());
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
builder.Services.AddHttpClient("tarkov-assets", client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd("10000Hours/1.0 (+https://10000hours.meme)");
    client.Timeout = TimeSpan.FromSeconds(60);
});
builder.Services.AddSingleton(new ImageStore(Path.GetFullPath(
    builder.Configuration["Catalog:ImageDirectory"] ?? Path.Combine("App_Data", "images"),
    builder.Environment.ContentRootPath)));
builder.Services.AddSingleton<TarkovFeedSource>();
builder.Services.AddSingleton<ItemImageSync>();
builder.Services.AddSingleton<ExtraImageSync>();
builder.Services.AddSingleton<WikiRecentChangesClient>();
builder.Services.AddSingleton<WikiChangeMonitor>();
builder.Services.AddSingleton<WikiCatalogApiClient>();
builder.Services.AddSingleton<TarkovTraderPriceSyncClient>();
builder.Services.AddSingleton<TarkovQuestSyncClient>();
builder.Services.AddSingleton<TarkovGameDataSyncClient>();
builder.Services.AddSingleton<WikiCatalogImporter>();
builder.Services.AddSingleton(_ => PopularityOverrides.Load(
    Path.Combine(builder.Environment.ContentRootPath, PopularityOverrides.FileName)));
builder.Services.AddSingleton<PopularitySync>();
builder.Services.AddSingleton(_ => QuestionWeights.FromConfiguration(builder.Configuration));
builder.Services.AddSingleton<QuizQuestionGenerator>();
builder.Services.AddSingleton<CatalogSyncJob>();
builder.Services.AddSingleton<RoundExporter>();

using var host = builder.Build();
var logger = host.Services.GetRequiredService<ILogger<CatalogSyncJob>>();
var itemNameLogger = host.Services.GetRequiredService<ILogger<ItemNameSource>>();
var itemNameSettings = new ItemNameSettings(
    itemNames,
    host.Services.GetRequiredService<ImageStore>().Directory,
    warning => itemNameLogger.LogWarning("{Warning}", warning));
ItemNameSource.Configure(itemNameSettings);

try
{
    await using (var scope = host.Services.CreateAsyncScope())
    {
        var dbContextFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<CatalogDbContext>>();
        await using var dbContext = await dbContextFactory.CreateDbContextAsync();
        await dbContext.Database.MigrateAsync();
    }

    // Wrong question weights stop every command, also the ones that only refresh the catalog.
    var generator = host.Services.GetRequiredService<QuizQuestionGenerator>();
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
            await PrintSampleAsync(generator, args, builder.Configuration["category"]);
            break;
        case "stats":
            await PrintStatsAsync(generator, args);
            break;
        case "export":
            await RunExportAsync(host.Services, builder.Configuration, builder.Environment.ContentRootPath);
            break;
        case "prices":
            await job.SyncPricesAsync(CancellationToken.None);
            break;
        case "quests":
            await job.SyncQuestsOnlyAsync(CancellationToken.None);
            break;
        case "gamedata":
            await job.SyncGameDataOnlyAsync(CancellationToken.None);
            break;
        case "popularity":
            await job.SyncPopularityOnlyAsync(CancellationToken.None);
            break;
        case "images":
            await job.SyncImagesAsync(CancellationToken.None);
            break;
        case "name-candidates":
            await PrintNameCandidatesAsync(
                host.Services.GetRequiredService<IDbContextFactory<CatalogDbContext>>(), itemNameSettings);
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
    value is "import" or "sync" or "prices" or "quests" or "gamedata" or "popularity" or "images" or "sample" or "stats" or "export" or "question"
        or "name-candidates";

// For Gil's review: every "Name this item" subject with its four answers, then what is left out and why.
static async Task PrintNameCandidatesAsync(IDbContextFactory<CatalogDbContext> dbContextFactory, ItemNameSettings settings)
{
    var catalog = await QuestionCatalog.LoadAsync(dbContextFactory);
    var candidates = ItemNameSource.Candidates(catalog, settings);
    foreach (var subject in candidates.Subjects
                 .OrderByDescending(subject => subject.IsCurated)
                 .ThenBy(subject => subject.Mode)
                 .ThenBy(subject => subject.Label, StringComparer.OrdinalIgnoreCase))
    {
        Console.WriteLine(
            $"{(subject.IsCurated ? "curated" : "auto"),-7} | {subject.ModeText,-11} | {subject.Item.Name} [{subject.Item.Tier}] | "
            + $"right: {subject.Label} | wrong: {string.Join(" / ", subject.WrongLabels)}");
    }

    foreach (var line in candidates.Skipped)
    {
        Console.WriteLine($"skipped: {line}");
    }

    foreach (var line in candidates.Warnings)
    {
        Console.WriteLine($"warning: {line}");
    }

    var subjects = candidates.Subjects;
    Console.WriteLine(
        $"Pool: {subjects.Count} subjects ({subjects.Count(subject => subject.IsCurated)} curated, "
        + $"{subjects.Count(subject => !subject.IsCurated)} automatic; "
        + $"{subjects.Count(subject => subject.Mode == ItemNameMode.LookAlike)} look-alike, "
        + $"{subjects.Count(subject => subject.Mode == ItemNameMode.Mixed)} mixed, "
        + $"{subjects.Count(subject => subject.Mode == ItemNameMode.Misspelling)} misspelling; "
        + $"{subjects.Count(subject => subject.Item.Tier == PopularityTier.Obscure)} obscure). "
        + $"{candidates.Skipped.Count} skipped, {candidates.Warnings.Count} warning(s).");
}

static async Task RunExportAsync(IServiceProvider services, IConfiguration configuration, string contentRoot)
{
    var outSetting = configuration["out"];
    if (string.IsNullOrWhiteSpace(outSetting))
    {
        throw new ArgumentException("export requires --out <dir>.");
    }

    var outputDirectory = Path.GetFullPath(outSetting);
    var imageDirectory = Path.GetFullPath(
        configuration["Catalog:ImageDirectory"] ?? Path.Combine("App_Data", "images"),
        contentRoot);
    var fromHour = ParseUtcHour(configuration["from"], "--from");
    var untilHour = ParseUtcHour(configuration["until"], "--until");
    var manifest = await LoadManifestAsync(configuration["manifest"]);

    var result = await services.GetRequiredService<RoundExporter>().ExportAsync(
        outputDirectory, imageDirectory, DateTime.UtcNow, fromHour, untilHour, manifest, CancellationToken.None);
    Console.WriteLine(result.CoveredUntilUtc is { } covered
        ? $"Exported {result.HoursWritten} hour(s) ({result.HoursSkipped} already existed), "
            + $"{result.ImagesCopied} image(s) copied. Covered until {RoundExporter.FormatUtc(covered)}."
        : "Nothing to export.");
}

// Looks up one question by its ID (its round number) in the published hour files. Exit codes: 0 found, 1 not found
// or the download failed, 2 the ID is not an ID.
static async Task<int> RunQuestionAsync(string[] args, IConfiguration configuration)
{
    long round;
    try
    {
        round = QuestionLookup.ParseRoundId(FindPositional(args));
    }
    catch (ArgumentException exception)
    {
        Console.Error.WriteLine(exception.Message);
        Console.Error.WriteLine("Usage: dotnet run -- question <id> [--origin <url>]   (quote the ID: \"#89860830\")");
        return 2;
    }

    var origin = string.IsNullOrWhiteSpace(configuration["origin"]) ? QuestionLookup.DefaultOrigin : configuration["origin"]!;
    if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri) || originUri.Scheme is not ("http" or "https"))
    {
        Console.Error.WriteLine($"--origin must be an http or https URL, not \"{origin}\".");
        return 2;
    }

    var url = QuestionLookup.HourFileUrl(origin, round);
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    client.DefaultRequestHeaders.UserAgent.ParseAdd("10000Hours/1.0 (+https://10000hours.meme)");
    HourFile? file;
    try
    {
        file = await QuestionLookup.FetchHourAsync(client, url, CancellationToken.None);
    }
    catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or TaskCanceledException)
    {
        Console.Error.WriteLine($"Could not read question #{round} from {url}: {exception.Message}");
        return 1;
    }

    if (file is null)
    {
        Console.Error.WriteLine(
            $"Question #{round} is not published yet: the hour starting {RoundExporter.FormatUtc(QuestionLookup.HourStartUtc(round))} "
            + $"has no file at {url} (404).");
        return 1;
    }

    var entry = file.Rounds.FirstOrDefault(candidate => candidate.Round == round);
    if (entry is null)
    {
        Console.Error.WriteLine($"Question #{round} is missing from its hour file {url}.");
        return 1;
    }

    foreach (var line in QuestionLookup.Format(round, entry, origin))
    {
        Console.WriteLine(line);
    }

    return 0;
}

// The first argument after the command that is not an option or an option's value.
static string? FindPositional(string[] args)
{
    for (var index = 1; index < args.Length; index++)
    {
        if (args[index] == "--origin")
        {
            index++;
        }
        else if (!args[index].StartsWith("--", StringComparison.Ordinal))
        {
            return args[index];
        }
    }

    return null;
}

static DateTime? ParseUtcHour(string? value, string name)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        return null;
    }

    var culture = System.Globalization.CultureInfo.InvariantCulture;
    var styles = System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal;
    if (DateTime.TryParseExact(value, "yyyyMMddHH", culture, styles, out var parsed)
        || DateTime.TryParse(value, culture, styles, out parsed))
    {
        return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
    }

    throw new ArgumentException($"{name} must be a UTC time such as 2026-12-14T06:00:00Z or 2026121406.");
}

// A missing manifest (file not found / HTTP 404) means "first run"; any other failure aborts the export.
static async Task<Manifest?> LoadManifestAsync(string? source)
{
    if (string.IsNullOrWhiteSpace(source))
    {
        return null;
    }

    string json;
    if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("10000Hours/1.0 (+https://10000hours.meme)");
        using var response = await client.GetAsync(uri);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        json = await response.Content.ReadAsStringAsync();
    }
    else
    {
        var path = Path.GetFullPath(source);
        if (!File.Exists(path))
        {
            return null;
        }

        json = await File.ReadAllTextAsync(path);
    }

    return RoundExporter.ParseManifest(json)
        ?? throw new InvalidOperationException("The manifest is empty or invalid.");
}

// Debug command: prints generated questions, from the round running now, so a human can check they read well.
static async Task PrintSampleAsync(QuizQuestionGenerator generator, string[] args, string? category)
{
    if (category is not null && !generator.Schedule.Categories.Contains(category))
    {
        throw new ArgumentException(
            $"Category \"{category}\" is not in the cycle (unknown, weight 0 or no question source). "
            + $"In the cycle: {string.Join(", ", generator.Schedule.Categories)}. "
            + $"To try one that is off, add --{QuestionWeights.ConfigurationSection}:<key>=1.");
    }

    var count = args.Length > 1 && int.TryParse(args[1], out var parsed) && parsed > 0 ? parsed : 50;
    var round = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / RoundExporter.RoundSeconds;
    // A category without any question (an empty catalog) must not search for ever.
    var lastRound = round + Math.Max(count, 100L) * generator.Schedule.Cycle.Count;
    for (var printed = 0; printed < count && round < lastRound; round++)
    {
        var question = await generator.GenerateAsync(RoundExporter.GameSlug, round);
        if (category is not null && question?.Category != category)
        {
            continue;
        }

        printed++;
        if (question is null)
        {
            Console.WriteLine($"#{printed} (round {round}): no question");
            continue;
        }

        Console.WriteLine($"#{printed} (round {round}, {question.Category}) "
            + (question.ItemName is { } itemName ? $"[{itemName}] " : string.Empty)
            + question.Question
            + (question.QuestionImageKey is { } imageKey ? $"  [image {imageKey}]"
                : question.QuestionItemPageId is { } pageId ? $"  [image of page {pageId}]"
                : string.Empty));
        if (question.Recipe is { Count: > 0 } recipe)
        {
            Console.WriteLine("    Recipe: " + string.Join(
                ", ",
                recipe.Select(part => QuestionLookup.FormatRecipePart(part.Label, part.Count, part.IsTool))));
        }

        for (var answer = 0; answer < question.Answers.Count; answer++)
        {
            var option = question.Answers[answer];
            Console.WriteLine($"    {(char)('A' + answer)}) {option.Label}"
                + (option.RevealDetail is null ? string.Empty : $"   ({option.RevealDetail})")
                + (option.ImageKey is null ? string.Empty : $"   [image {option.ImageKey}]")
                + (answer == question.CorrectAnswerIndex ? "   <== correct" : string.Empty));
        }
    }
}

static async Task PrintStatsAsync(QuizQuestionGenerator generator, string[] args)
{
    if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal))
    {
        throw new ArgumentException("stats requires the folder of an export: stats <dir>.");
    }

    var stats = await RoundStats.ReadAsync(Path.GetFullPath(args[1]));
    foreach (var line in stats.Format(generator.Schedule))
    {
        Console.WriteLine(line);
    }
}
