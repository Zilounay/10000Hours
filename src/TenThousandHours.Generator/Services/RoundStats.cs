using System.Text.Json;
using TenThousandHours.Questions;

namespace TenThousandHours.Services;

/// <summary>Counts the questions per category in an exported folder (the <c>stats</c> command).</summary>
public sealed record RoundStats(
    int Hours,
    int Rounds,
    int EmptyRounds,
    int RepeatsWithinAnHour,
    IReadOnlyDictionary<string, int> Categories)
{
    /// <summary>For hours exported before the category was written.</summary>
    public const string NoCategory = "(no category)";

    /// <summary>Reads every hour file below the folder: an export, or just its "rounds" folder.</summary>
    public static async Task<RoundStats> ReadAsync(string directory, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"There is no folder {directory}.");
        }

        var files = Directory
            .EnumerateFiles(directory, "??????????.json", SearchOption.AllDirectories)
            .Where(path => Path.GetFileNameWithoutExtension(path).All(char.IsAsciiDigit))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var categories = new Dictionary<string, int>(StringComparer.Ordinal);
        int rounds = 0, empty = 0, repeats = 0;
        foreach (var path in files)
        {
            var hour = RoundExporter.ParseHourFile(await File.ReadAllTextAsync(path, cancellationToken))
                ?? throw new InvalidDataException($"{path} is not an hour file.");
            var asked = new HashSet<string>(StringComparer.Ordinal);
            foreach (var round in hour.Rounds)
            {
                rounds++;
                if (round.Question is null)
                {
                    empty++;
                    continue;
                }

                var category = round.Category ?? NoCategory;
                categories[category] = categories.GetValueOrDefault(category) + 1;
                // The answers count only when the question does not name its item.
                var answers = round.ItemName is null
                    ? round.Answers!.Select(answer => answer.Label).Order(StringComparer.Ordinal)
                    : Enumerable.Empty<string>();
                if (!asked.Add(string.Join('\n', answers.Prepend(round.ItemName).Prepend(round.Question))))
                {
                    repeats++;
                }
            }
        }

        return new RoundStats(files.Length, rounds, empty, repeats, categories);
    }

    /// <summary>One line per category, next to the share its weight stands for.</summary>
    public IEnumerable<string> Format(QuestionSchedule schedule)
    {
        yield return $"{Hours} hour file(s), {Rounds} rounds, {EmptyRounds} without a question, "
            + $"{RepeatsWithinAnHour} repeated within their hour.";
        yield return string.Empty;
        yield return $"{"Category",-14}{"Count",8}{"Share",9}{"Per hour",10}{"Planned",9}";
        var names = QuestionWeights.Categories
            .Where(category => Categories.ContainsKey(category) || schedule.Categories.Contains(category))
            .Concat(Categories.Keys.Except(QuestionWeights.Categories).Order(StringComparer.Ordinal));
        foreach (var name in names)
        {
            var count = Categories.GetValueOrDefault(name);
            var planned = (double)schedule.Cycle.Count(category => category == name) / schedule.Cycle.Count;
            yield return FormattableString.Invariant(
                $"{name,-14}{count,8}{100.0 * count / Math.Max(1, Rounds),8:0.0}%{(double)count / Math.Max(1, Hours),10:0.0}{100 * planned,8:0.0}%");
        }
    }
}
