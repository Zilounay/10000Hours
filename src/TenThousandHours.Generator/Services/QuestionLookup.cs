using System.Globalization;
using System.Net;
using System.Text.Json;

namespace TenThousandHours.Services;

/// <summary>
/// Backs the <c>question</c> command. A question ID is its round number, so the hour file that holds it can be found
/// from the ID alone (see "Data contracts" in the rework plan).
/// </summary>
public static class QuestionLookup
{
    public const string DefaultOrigin = "https://data.10000hours.meme";

    // 9999-12-31T23:59:59Z, the last second DateTime can show.
    private const long MaxUnixSeconds = 253402300799;

    /// <summary>
    /// Reads "89860830" or "#89860830" (spaces around it are ignored).
    /// Throws an ArgumentException whose message says what is wrong.
    /// </summary>
    public static long ParseRoundId(string? text)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        var digits = trimmed.StartsWith('#') ? trimmed[1..] : trimmed;
        if (digits.Length == 0)
        {
            throw new ArgumentException("Give a question ID, such as #89860830 or 89860830.");
        }

        if (!digits.All(char.IsAsciiDigit))
        {
            throw new ArgumentException(
                $"\"{text}\" is not a question ID. An ID is a number such as #89860830 or 89860830.");
        }

        if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var round)
            || round < 1
            || round > MaxUnixSeconds / RoundExporter.RoundSeconds)
        {
            throw new ArgumentException($"\"{text}\" is not a question ID: no question has that number.");
        }

        return round;
    }

    /// <summary>The UTC hour whose hour file holds the round (180 rounds per hour).</summary>
    public static DateTime HourStartUtc(long round) =>
        RoundExporter.FloorToHour(RoundStartUtc(round));

    /// <summary>When the round starts: its question phase begins then, and its reveal 15 s later.</summary>
    public static DateTime RoundStartUtc(long round) =>
        DateTimeOffset.FromUnixTimeSeconds(round * RoundExporter.RoundSeconds).UtcDateTime;

    public static string HourFileUrl(string origin, long round) =>
        $"{TrimOrigin(origin)}/rounds/{RoundExporter.GameSlug}/{RoundExporter.HourFileName(HourStartUtc(round))}";

    /// <summary>
    /// Downloads an hour file. Returns null when the hour is not published (HTTP 404); other failures throw.
    /// </summary>
    public static async Task<HourFile?> FetchHourAsync(HttpClient client, string url, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(url, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            return RoundExporter.ParseHourFile(json)
                ?? throw new InvalidOperationException($"{url} is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"{url} is not an hour file: {exception.Message}", exception);
        }
    }

    /// <summary>Lines for the console. Image paths in the file are relative to the data origin, so they become URLs.</summary>
    public static IReadOnlyList<string> Format(long round, HourFileRound entry, string origin)
    {
        var root = TrimOrigin(origin);
        var lines = new List<string>
        {
            $"Question #{round}",
            $"Starts {RoundExporter.FormatUtc(RoundStartUtc(round))}: the question shows for 15 s, then the reveal for 5 s.",
        };

        if (string.IsNullOrEmpty(entry.Question))
        {
            lines.Add("No question for this round: the generator could not make one.");
            return lines;
        }

        lines.Add($"Question: {entry.Question}");
        lines.Add($"Item: {entry.ItemName ?? "(none recorded)"}");
        lines.Add($"Category: {entry.Category ?? "(none recorded)"}");
        lines.Add($"Image: {AbsoluteUrl(root, entry.Image)}");
        if (entry.Recipe is { Count: > 0 } recipe)
        {
            lines.Add("Recipe:");
            foreach (var part in recipe)
            {
                lines.Add($"  {FormatRecipePart(part.Label, part.Count, part.Tool)}");
                if (part.Image is not null)
                {
                    lines.Add($"     image: {AbsoluteUrl(root, part.Image)}");
                }
            }
        }

        lines.Add("Answers:");
        var answers = entry.Answers ?? [];
        for (var index = 0; index < answers.Count; index++)
        {
            var answer = answers[index];
            var correct = index == entry.Correct ? "   <== correct" : string.Empty;
            lines.Add($"  {(char)('A' + index)}) {answer.Label}{correct}");
            if (answer.Detail is { Length: > 0 } detail)
            {
                lines.Add($"     {detail}");
            }

            if (answer.Image is not null)
            {
                lines.Add($"     image: {AbsoluteUrl(root, answer.Image)}");
            }
        }

        return lines;
    }

    /// <summary>"2x Pack of sugar", "1x Screwdriver (tool)": one part of a recipe, for the console.</summary>
    public static string FormatRecipePart(string label, int count, bool tool) =>
        $"{count}x {label}{(tool ? " (tool)" : string.Empty)}";

    private static string TrimOrigin(string origin) => origin.TrimEnd('/');

    private static string AbsoluteUrl(string root, string? path) =>
        path is null ? "(none)" : $"{root}/{path.TrimStart('/')}";
}
