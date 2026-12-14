using System.Net;
using System.Text;
using TenThousandHours.Services;
using Xunit;

namespace TenThousandHours.Tests;

public sealed class QuestionLookupTests
{
    private const string Origin = "https://data.10000hours.meme";

    // 2026-12-14T06:00:00Z, the first round of that hour.
    private static readonly long FirstRound = new DateTimeOffset(2026, 12, 14, 6, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() / 20;

    [Theory]
    [InlineData("89860830", 89860830)]
    [InlineData("#89860830", 89860830)]
    [InlineData("  #89860830  ", 89860830)]
    [InlineData("1", 1)]
    public void Parses_an_id_with_or_without_hash(string text, long expected)
    {
        Assert.Equal(expected, QuestionLookup.ParseRoundId(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("#")]
    [InlineData("abc")]
    [InlineData("#8986x083")]
    [InlineData("-5")]
    [InlineData("+5")]
    [InlineData("89860830.5")]
    [InlineData("0")]
    [InlineData("#0")]
    [InlineData("99999999999999999999")]
    public void Rejects_text_that_is_not_an_id(string? text)
    {
        var exception = Assert.Throws<ArgumentException>(() => QuestionLookup.ParseRoundId(text));
        Assert.False(string.IsNullOrWhiteSpace(exception.Message));
    }

    [Fact]
    public void Hour_of_a_round_is_the_hour_of_its_start_time()
    {
        // 180 rounds per hour: the first and the last round of the hour, then the first round of the next hour.
        Assert.Equal(new DateTime(2026, 12, 14, 6, 0, 0, DateTimeKind.Utc), QuestionLookup.HourStartUtc(FirstRound));
        Assert.Equal(new DateTime(2026, 12, 14, 6, 0, 0, DateTimeKind.Utc), QuestionLookup.HourStartUtc(FirstRound + 179));
        Assert.Equal(new DateTime(2026, 12, 14, 7, 0, 0, DateTimeKind.Utc), QuestionLookup.HourStartUtc(FirstRound + 180));
    }

    [Fact]
    public void Round_start_is_the_round_times_twenty_seconds()
    {
        Assert.Equal(new DateTime(2026, 12, 14, 6, 0, 20, DateTimeKind.Utc), QuestionLookup.RoundStartUtc(FirstRound + 1));
    }

    [Theory]
    [InlineData("https://data.10000hours.meme", "https://data.10000hours.meme/rounds/escape-from-tarkov/2026121406.json")]
    [InlineData("https://data.10000hours.meme/", "https://data.10000hours.meme/rounds/escape-from-tarkov/2026121406.json")]
    [InlineData("http://localhost:8788//", "http://localhost:8788/rounds/escape-from-tarkov/2026121406.json")]
    public void Builds_the_hour_file_url(string origin, string expected)
    {
        Assert.Equal(expected, QuestionLookup.HourFileUrl(origin, FirstRound));
    }

    [Fact]
    public void Formats_a_question_with_item_name_category_and_correct_answer()
    {
        var entry = new HourFileRound(
            FirstRound,
            "What is the penetration of this ammo?",
            "images/1234.png",
            [
                new HourFileAnswer("44", null, null),
                new HourFileAnswer("M855A1", "images/987.png", "Weight: 3.1 kg"),
            ],
            1,
            ItemName: "M855A1",
            Category: "ammo");

        var lines = QuestionLookup.Format(FirstRound, entry, Origin + "/");

        Assert.Equal($"Question #{FirstRound}", lines[0]);
        Assert.Contains("Starts 2026-12-14T06:00:00Z", lines[1]);
        Assert.Contains("Question: What is the penetration of this ammo?", lines);
        Assert.Contains("Item: M855A1", lines);
        Assert.Contains("Category: ammo", lines);
        Assert.Contains("Image: https://data.10000hours.meme/images/1234.png", lines);
        Assert.Contains("  A) 44", lines);
        Assert.Contains("  B) M855A1   <== correct", lines);
        Assert.Contains("     Weight: 3.1 kg", lines);
        Assert.Contains("     image: https://data.10000hours.meme/images/987.png", lines);
    }

    [Fact]
    public void Old_hour_files_without_item_name_or_category_say_so()
    {
        var entry = new HourFileRound(
            FirstRound,
            "What is the weight of this item?",
            null,
            [new HourFileAnswer("1 kg", null, null), new HourFileAnswer("2 kg", null, null),
                new HourFileAnswer("3 kg", null, null), new HourFileAnswer("4 kg", null, null)],
            0);

        var lines = QuestionLookup.Format(FirstRound, entry, Origin);

        Assert.Contains("Item: (none recorded)", lines);
        Assert.Contains("Category: (none recorded)", lines);
        Assert.Contains("Image: (none)", lines);
    }

    [Fact]
    public void A_round_without_a_question_says_so()
    {
        var entry = new HourFileRound(FirstRound, null, null, null, null);

        var lines = QuestionLookup.Format(FirstRound, entry, Origin);

        Assert.Equal(3, lines.Count);
        Assert.Equal("No question for this round: the generator could not make one.", lines[2]);
    }

    [Fact]
    public async Task Returns_null_when_the_hour_is_not_published()
    {
        var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));

        Assert.Null(await QuestionLookup.FetchHourAsync(client, QuestionLookup.HourFileUrl(Origin, FirstRound), CancellationToken.None));
    }

    [Fact]
    public async Task Reads_an_hour_file()
    {
        const string json = """
            {"version":1,"game":"escape-from-tarkov","hourStartUtc":"2026-12-14T06:00:00Z","roundSeconds":20,
             "questionSeconds":15,"rounds":[{"round":89860830,"question":"Q?","image":null,
             "answers":[{"label":"a","image":null,"detail":null}],"correct":0}]}
            """;
        var client = new HttpClient(new StubHandler(_ => Json(json)));

        var file = await QuestionLookup.FetchHourAsync(client, "https://example.invalid/x.json", CancellationToken.None);

        Assert.NotNull(file);
        Assert.Equal(89860830, file.Rounds[0].Round);
        Assert.Null(file.Rounds[0].ItemName);
    }

    [Fact]
    public async Task Server_errors_throw()
    {
        var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            QuestionLookup.FetchHourAsync(client, "https://example.invalid/x.json", CancellationToken.None));
    }

    [Fact]
    public async Task A_file_that_is_not_an_hour_file_throws()
    {
        var client = new HttpClient(new StubHandler(_ => Json("<html>oops</html>")));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            QuestionLookup.FetchHourAsync(client, "https://example.invalid/x.json", CancellationToken.None));
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>Answers every request itself, so the tests never reach the network.</summary>
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
