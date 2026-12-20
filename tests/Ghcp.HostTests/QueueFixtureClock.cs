using System.Text.Json;

namespace Ghcp.HostTests;

internal sealed class QueueFixtureClock
{
    public static readonly DateTimeOffset Start = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);

    private QueueFixtureClock(ObservingFakeTimeProvider clock, double random, int maxRetries, TimeSpan? advance)
    {
        Clock = clock;
        Random = random;
        MaxRetries = maxRetries;
        Advance = advance;
    }

    public ObservingFakeTimeProvider Clock { get; }
    public double Random { get; }
    public int MaxRetries { get; }
    private TimeSpan? Advance { get; }

    public static QueueFixtureClock Open(string directory, string caseName, bool regenerated, bool pinRetries)
    {
        if (!regenerated)
        {
            return new QueueFixtureClock(new ObservingFakeTimeProvider(Start), 0.5, pinRetries ? 0 : 1, advance: null);
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, caseName + ".meta.json")));
        JsonElement meta = document.RootElement;
        DateTimeOffset start = meta.GetProperty("startTime").GetDateTimeOffset();
        int maxRetries = meta.GetProperty("maxRetries").GetInt32();
        return new QueueFixtureClock(
            new ObservingFakeTimeProvider(start),
            meta.GetProperty("random").GetDouble(),
            maxRetries,
            maxRetries == 0 ? null : TimeSpan.FromMilliseconds(meta.GetProperty("advanceMs").GetInt32()));
    }

    public async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage message, CancellationToken ct)
    {
        long sequence = Clock.TimerSequence;
        Task<HttpResponseMessage> sending = client.SendAsync(message, HttpCompletionOption.ResponseContentRead, ct);
        if (Advance is { } delay)
        {
            Task observed = Clock.WaitForTimerAsync(delay, sequence);
            if (await Task.WhenAny(sending, observed).WaitAsync(ct) == observed)
            {
                Clock.Advance(delay);
            }
        }

        return await sending;
    }
}
