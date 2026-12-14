using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace TenThousandHours.Services;

/// <summary>Counts the outgoing HTTP requests per host, so a run can report how much it asked of public sites.</summary>
public sealed class CountingHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpRequestCounter.Count(request.RequestUri?.Host ?? "?");
        return base.SendAsync(request, cancellationToken);
    }
}

public static class HttpRequestCounter
{
    private static readonly ConcurrentDictionary<string, int> Counts = new();

    public static void Count(string host) => Counts.AddOrUpdate(host, 1, (_, count) => count + 1);

    public static IReadOnlyDictionary<string, int> Snapshot() => new Dictionary<string, int>(Counts);

    public static void Log(ILogger logger) =>
        logger.LogInformation(
            "HTTP requests this run: {Counts}.",
            string.Join(", ", Snapshot().OrderBy(pair => pair.Key).Select(pair => $"{pair.Key} {pair.Value}")));
}
