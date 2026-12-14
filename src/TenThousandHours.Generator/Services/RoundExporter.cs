using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TenThousandHours.Data;
using TenThousandHours.Questions;

namespace TenThousandHours.Services;

public sealed record HourFileAnswer(string Label, string? Image, string? Detail);

public sealed record HourFileRound(
    long Round,
    string? Question,
    string? Image,
    IReadOnlyList<HourFileAnswer>? Answers,
    int? Correct,
    string? ItemName = null,
    string? Category = null);

public sealed record HourFile(
    int Version,
    string Game,
    string HourStartUtc,
    int RoundSeconds,
    int QuestionSeconds,
    IReadOnlyList<HourFileRound> Rounds);

public sealed record ManifestGame(string CoveredUntilUtc);

public sealed record Manifest(
    int Version,
    SortedDictionary<string, ManifestGame> Games,
    string GeneratedAtUtc);

/// <summary>Thrown when too many rounds of an hour have no question; nothing has been written.</summary>
public sealed class EmptyCatalogException(string message) : Exception(message);

public sealed record ExportResult(int HoursWritten, int HoursSkipped, int ImagesCopied, DateTime? CoveredUntilUtc);

/// <summary>How well known the items are in the questions with four items as answers.</summary>
internal sealed record AnswerMix(int Questions, int AtLeastTwoKnown, int FourObscure)
{
    public static AnswerMix Count(IEnumerable<GeneratedQuizQuestion?> questions, Func<long, PopularityTier?> tierOf)
    {
        var answers = questions
            .Where(question => question is not null && question.Answers.All(answer => answer.ItemPageId is not null))
            .Select(question => question!.Answers.Select(answer => tierOf(answer.ItemPageId!.Value)).ToArray())
            .ToArray();
        return new AnswerMix(
            answers.Length,
            answers.Count(tiers => tiers.Count(tier => tier == PopularityTier.Known) >= 2),
            answers.Count(tiers => tiers.All(tier => tier == PopularityTier.Obscure)));
    }
}

/// <summary>
/// Writes the static hour files, images and manifest described in the "Data contracts" section of the rework plan.
/// </summary>
public sealed class RoundExporter(
    QuizQuestionGenerator generator,
    IDbContextFactory<CatalogDbContext> dbContextFactory,
    ILogger<RoundExporter> logger)
{
    public const string GameSlug = "escape-from-tarkov";
    public const int RoundSeconds = 20;
    public const int QuestionSeconds = 15;
    public const int RoundsPerHour = 3600 / RoundSeconds;

    /// <summary>An hour with more empty rounds than this (10% of the hour) is not published.</summary>
    public const int MaxEmptyRoundsPerHour = RoundsPerHour / 10;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // The contract always lists "image" and "detail" (as null), so nulls are written.
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public static string FormatUtc(DateTime utc) =>
        utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static string HourFileName(DateTime hourStartUtc) =>
        hourStartUtc.ToString("yyyyMMddHH", CultureInfo.InvariantCulture) + ".json";

    public static DateTime FloorToHour(DateTime utc) =>
        new(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, DateTimeKind.Utc);

    public static DateTime CeilToHour(DateTime utc)
    {
        var floored = FloorToHour(utc);
        return floored == utc ? floored : floored.AddHours(1);
    }

    /// <summary>
    /// Works out the hours to publish. Returns null when there is nothing to do (from >= until).
    /// </summary>
    public static (DateTime From, DateTime Until)? ResolveRange(
        DateTime nowUtc,
        DateTime? from,
        DateTime? until,
        DateTime? manifestCoveredUntilUtc)
    {
        var start = from is { } explicitFrom
            ? CeilToHour(explicitFrom)
            : manifestCoveredUntilUtc is { } covered
                // After an outage the hours in between are not back-filled: start at the hour running now.
                ? covered < nowUtc ? FloorToHour(nowUtc) : CeilToHour(covered)
                : CeilToHour(nowUtc);
        var end = FloorToHour(until ?? nowUtc.AddHours(24));
        return start >= end ? null : (start, end);
    }

    public static string SerializeHourFile(HourFile file) => JsonSerializer.Serialize(file, JsonOptions);

    public static HourFile? ParseHourFile(string json) => JsonSerializer.Deserialize<HourFile>(json, JsonOptions);

    public static string SerializeManifest(Manifest manifest) => JsonSerializer.Serialize(manifest, JsonOptions);

    public static Manifest? ParseManifest(string json) => JsonSerializer.Deserialize<Manifest>(json, JsonOptions);

    public static DateTime? ParseManifestCoveredUntil(Manifest? manifest) =>
        manifest is not null
        && manifest.Games.TryGetValue(GameSlug, out var game)
        && DateTime.TryParse(
            game.CoveredUntilUtc,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var covered)
            ? covered
            : null;

    public static HourFile BuildHourFile(
        DateTime hourStartUtc,
        IReadOnlyList<GeneratedQuizQuestion?> questions,
        IReadOnlyDictionary<long, string> imagePaths)
    {
        if (questions.Count != RoundsPerHour)
        {
            throw new ArgumentException($"An hour needs exactly {RoundsPerHour} rounds.", nameof(questions));
        }

        var firstRound = new DateTimeOffset(hourStartUtc, TimeSpan.Zero).ToUnixTimeSeconds() / RoundSeconds;
        string? ImageFor(long? pageId) =>
            pageId is { } id && imagePaths.TryGetValue(id, out var path) ? path : null;

        var rounds = questions
            .Select((question, index) => question is null
                ? new HourFileRound(firstRound + index, null, null, null, null)
                : new HourFileRound(
                    firstRound + index,
                    question.Question,
                    ImageFor(question.QuestionItemPageId),
                    question.Answers
                        .Select(answer => new HourFileAnswer(
                            answer.Label,
                            ImageFor(answer.ItemPageId),
                            answer.RevealDetail))
                        .ToArray(),
                    question.CorrectAnswerIndex,
                    question.ItemName,
                    question.Category))
            .ToArray();

        return new HourFile(1, GameSlug, FormatUtc(hourStartUtc), RoundSeconds, QuestionSeconds, rounds);
    }

    public async Task<ExportResult> ExportAsync(
        string outputDirectory,
        string imageDirectory,
        DateTime nowUtc,
        DateTime? from,
        DateTime? until,
        Manifest? existingManifest,
        CancellationToken cancellationToken)
    {
        var range = ResolveRange(nowUtc, from, until, ParseManifestCoveredUntil(existingManifest));
        if (range is null)
        {
            logger.LogInformation("Nothing to export: the requested range is empty.");
            return new ExportResult(0, 0, 0, null);
        }

        var (start, end) = range.Value;
        var roundsDirectory = Path.Combine(outputDirectory, "rounds", GameSlug);

        // Step 1: generate every missing hour in memory and check it. Nothing is written until all of them pass.
        var pending = new List<(DateTime Hour, string Path, List<GeneratedQuizQuestion?> Questions)>();
        var hoursSkipped = 0;
        for (var hour = start; hour < end; hour = hour.AddHours(1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hourPath = Path.Combine(roundsDirectory, HourFileName(hour));
            if (File.Exists(hourPath))
            {
                // A published hour is immutable: never overwrite it.
                hoursSkipped++;
                continue;
            }

            var firstRound = new DateTimeOffset(hour, TimeSpan.Zero).ToUnixTimeSeconds() / RoundSeconds;
            var questions = new List<GeneratedQuizQuestion?>(RoundsPerHour);
            for (var index = 0; index < RoundsPerHour; index++)
            {
                questions.Add(await generator.GenerateAsync(GameSlug, firstRound + index, cancellationToken));
            }

            var empty = questions.Count(question => question is null);
            if (empty > MaxEmptyRoundsPerHour)
            {
                throw new EmptyCatalogException(
                    $"Hour {FormatUtc(hour)} has {empty} of {RoundsPerHour} rounds without a question "
                    + $"(more than {MaxEmptyRoundsPerHour} allowed). The catalog is empty or broken; nothing was written.");
            }

            pending.Add((hour, hourPath, questions));
        }

        // Step 2: write images and hour files.
        Directory.CreateDirectory(roundsDirectory);
        var hoursWritten = 0;
        var imagesCopied = 0;
        foreach (var (hour, hourPath, questions) in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pageIds = questions
                .Where(question => question is not null)
                .SelectMany(question => question!.Answers.Select(answer => answer.ItemPageId)
                    .Append(question.QuestionItemPageId))
                .OfType<long>()
                .Distinct()
                .ToArray();
            var imagePaths = await ResolveImagesAsync(pageIds, imageDirectory, cancellationToken);
            imagesCopied += CopyImages(imagePaths.Values, imageDirectory, outputDirectory);

            var json = SerializeHourFile(BuildHourFile(hour, questions, imagePaths));
            WriteAtomically(hourPath, json);
            hoursWritten++;
        }

        // The manifest goes last, only after every hour file and image is on disk.
        var games = new SortedDictionary<string, ManifestGame>(
            existingManifest?.Games ?? new SortedDictionary<string, ManifestGame>(),
            StringComparer.Ordinal)
        {
            [GameSlug] = new ManifestGame(FormatUtc(end))
        };
        var manifest = new Manifest(1, games, FormatUtc(FloorToHour(nowUtc)));
        WriteAtomically(Path.Combine(outputDirectory, "manifest.json"), SerializeManifest(manifest));

        logger.LogInformation(
            "Exported {Written} hour(s), skipped {Skipped} existing, copied {Images} image(s). Covered until {End}.",
            hoursWritten, hoursSkipped, imagesCopied, FormatUtc(end));
        await LogAnswerMixAsync(pending.SelectMany(hour => hour.Questions), cancellationToken);
        return new ExportResult(hoursWritten, hoursSkipped, imagesCopied, end);
    }

    /// <summary>Says how many of the questions with four items as answers show items that players know (T25).</summary>
    private async Task LogAnswerMixAsync(
        IEnumerable<GeneratedQuizQuestion?> questions,
        CancellationToken cancellationToken)
    {
        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var tiers = await dbContext.CatalogItems
            .AsNoTracking()
            .ToDictionaryAsync(item => item.PageId, item => item.PopularityTier, cancellationToken);
        var mix = AnswerMix.Count(questions, pageId => tiers.GetValueOrDefault(pageId));
        if (mix.Questions == 0)
        {
            return;
        }

        logger.LogInformation(
            "{Count} question(s) with four items as answers: {Share} with at least 2 known items, {Obscure} with four obscure ones.",
            mix.Questions,
            FormattableString.Invariant($"{100.0 * mix.AtLeastTwoKnown / mix.Questions:0.0}%"),
            mix.FourObscure);
    }

    /// <summary>
    /// Maps page id to its "images/{pageId}.{ext}?v={hash}" path, only for images that exist on disk. The file keeps its
    /// name when its picture changes, and Cloudflare and the browsers keep a copy for a day. The content hash gives a
    /// changed picture a new address, so nobody sees the old one.
    /// </summary>
    private async Task<IReadOnlyDictionary<long, string>> ResolveImagesAsync(
        long[] pageIds,
        string imageDirectory,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<long, string>();
        if (pageIds.Length == 0)
        {
            return result;
        }

        await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var keys = await dbContext.CatalogItems
            .AsNoTracking()
            .Where(item => pageIds.Contains(item.PageId) && item.ImageStorageKey != null)
            .Select(item => new { item.PageId, item.ImageStorageKey })
            .ToListAsync(cancellationToken);
        foreach (var key in keys)
        {
            var fileName = Path.GetFileName(key.ImageStorageKey!);
            var filePath = Path.Combine(imageDirectory, fileName);
            if (File.Exists(filePath))
            {
                var version = ImageVersion(await File.ReadAllBytesAsync(filePath, cancellationToken));
                result[key.PageId] = $"images/{fileName}?v={version}";
            }
            else
            {
                logger.LogWarning("Image file {File} for page {PageId} is missing; exporting without it.", fileName, key.PageId);
            }
        }

        return result;
    }

    /// <summary>The first 8 hex digits of the SHA-256 of the image.</summary>
    public static string ImageVersion(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content))[..8];

    private static int CopyImages(IEnumerable<string> imagePaths, string imageDirectory, string outputDirectory)
    {
        var targetDirectory = Path.Combine(outputDirectory, "images");
        Directory.CreateDirectory(targetDirectory);
        var copied = 0;
        foreach (var path in imagePaths)
        {
            var fileName = Path.GetFileName(path.Split('?')[0]);
            var source = new FileInfo(Path.Combine(imageDirectory, fileName));
            var target = new FileInfo(Path.Combine(targetDirectory, fileName));
            if (target.Exists && target.Length == source.Length)
            {
                continue;
            }

            File.Copy(source.FullName, target.FullName, overwrite: true);
            copied++;
        }

        return copied;
    }

    private static void WriteAtomically(string path, string content)
    {
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, content, new UTF8Encoding(false));
        File.Move(temporaryPath, path, overwrite: true);
    }
}
