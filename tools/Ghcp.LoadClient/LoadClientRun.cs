using System.Collections.Concurrent;
using System.Net.Http.Headers;

namespace Ghcp.LoadClient;

public static class LoadClientRun
{
    // The mock's credential contract (Ghcp.MockUpstream.MockCredentials); a literal repeated inline here
    // turns every bench sample into a 401 the moment the mock side changes.
    private const string CopilotIntegrationId = "vscode-chat";

    private static readonly double TicksToMicroseconds = 1_000_000.0 / TimeProvider.System.TimestampFrequency;

    public static async Task<LoadClientResult> ExecuteAsync(
        LoadClientOptions options,
        CancellationToken cancellationToken)
    {
        byte[] body = await File.ReadAllBytesAsync(options.BodyPath, cancellationToken);
        using var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = options.Concurrency,
            UseProxy = false,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        };
        using var client = new HttpClient(handler, disposeHandler: false)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        string url = options.Url.ToString();
        string? authorization = options.Bearer is string bearer ? "Bearer " + bearer : null;

        if (options.WarmupRequests > 0)
        {
            await RunPhaseAsync(
                client,
                url,
                authorization,
                body,
                options.Concurrency,
                options.WarmupRequests,
                samples: null,
                cancellationToken);
        }

        var samples = new ConcurrentQueue<long>();
        var counters = new PhaseCounters();
        long started = TimeProvider.System.GetTimestamp();
        await RunPhaseAsync(
            client,
            url,
            authorization,
            body,
            options.Concurrency,
            options.Requests,
            samples,
            cancellationToken,
            counters);
        double elapsedMs = (TimeProvider.System.GetTimestamp() - started) * TicksToMicroseconds / 1000.0;
        long[] measured = samples.ToArray();

        return Summarize(options, measured, counters.Errors, counters.ErrorSample, elapsedMs);
    }

    private static async Task RunPhaseAsync(
        HttpClient client,
        string url,
        string? authorization,
        byte[] body,
        int concurrency,
        int count,
        ConcurrentQueue<long>? samples,
        CancellationToken cancellationToken,
        PhaseCounters? counters = null)
    {
        int next = -1;

        await Parallel.ForEachAsync(
            Enumerable.Range(0, concurrency),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = concurrency,
                CancellationToken = cancellationToken,
            },
            async (_, token) =>
            {
                while (true)
                {
                    int index = Interlocked.Increment(ref next);

                    if (index >= count)
                    {
                        break;
                    }

                    long started = TimeProvider.System.GetTimestamp();

                    try
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Post, url)
                        {
                            Content = new ReadOnlyMemoryContent(body),
                        };
                        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

                        if (authorization is string value)
                        {
                            request.Headers.TryAddWithoutValidation("Authorization", value);
                            request.Headers.TryAddWithoutValidation("copilot-integration-id", CopilotIntegrationId);
                        }

                        using HttpResponseMessage response = await client.SendAsync(
                            request,
                            HttpCompletionOption.ResponseHeadersRead,
                            token);

                        await response.Content.CopyToAsync(Stream.Null, token);

                        if (!response.IsSuccessStatusCode)
                        {
                            counters?.RecordError($"HTTP {(int)response.StatusCode}");
                            continue;
                        }

                        samples?.Enqueue(TimeProvider.System.GetTimestamp() - started);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException)
                    {
                        counters?.RecordError(ex.Message);
                    }
                }
            });
    }

    private static LoadClientResult Summarize(
        LoadClientOptions options,
        long[] samples,
        int errors,
        string? errorSample,
        double elapsedMs)
    {
        var micros = new double[samples.Length];

        for (int i = 0; i < samples.Length; i++)
        {
            micros[i] = samples[i] * TicksToMicroseconds;
        }

        Array.Sort(micros);

        double mean = 0.0;

        foreach (double value in micros)
        {
            mean += value;
        }

        mean = micros.Length == 0 ? 0.0 : mean / micros.Length;

        return new LoadClientResult(
            options.Target,
            options.Url.ToString(),
            options.Concurrency,
            options.WarmupRequests,
            samples.Length,
            errors,
            errorSample,
            elapsedMs,
            elapsedMs <= 0.0 ? 0.0 : samples.Length * 1000.0 / elapsedMs,
            Percentile(micros, 0.0),
            mean,
            Percentile(micros, 0.50),
            Percentile(micros, 0.99),
            Percentile(micros, 1.0),
            micros);
    }

    private static double Percentile(double[] sorted, double percentile)
    {
        if (sorted.Length == 0)
        {
            return 0.0;
        }

        int rank = (int)Math.Ceiling(percentile * sorted.Length) - 1;
        return sorted[Math.Clamp(rank, 0, sorted.Length - 1)];
    }

    private sealed class PhaseCounters
    {
        private int _errors;
        private string? _errorSample;

        public int Errors => Volatile.Read(ref _errors);

        public string? ErrorSample => Volatile.Read(ref _errorSample);

        public void RecordError(string message)
        {
            Interlocked.Increment(ref _errors);
            Interlocked.CompareExchange(ref _errorSample, message, null);
        }
    }
}
