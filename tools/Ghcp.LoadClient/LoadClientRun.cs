using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;

namespace Ghcp.LoadClient;

public static class LoadClientRun
{
    // The mock's credential contract (Ghcp.MockUpstream.MockCredentials); a literal repeated inline here
    // turns every bench sample into a 401 the moment the mock side changes.
    private const string CopilotIntegrationId = "vscode-chat";

    /// <summary>Mock M2(c) marker prefix; the fixed-width payload lives inside a designated text field.</summary>
    private const string StampPrefix = "[[ghcp-send=";

    private const int StampDigits = 20;

    private const string StampSuffix = "]]";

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

        int warmupCount = 0;
        if (options.WarmupSeconds > 0 || options.WarmupRequests > 0)
        {
            warmupCount = await RunPhaseAsync(
                client,
                url,
                authorization,
                body,
                options.Concurrency,
                options.WarmupRequests,
                options.WarmupSeconds,
                samples: null,
                ttfbSamples: null,
                eventSamples: null,
                addEvents: null,
                cancellationToken,
                counters: null,
                requestTimeoutSeconds: options.RequestTimeoutSeconds);
        }

        var samples = new ConcurrentQueue<long>();
        var ttfbSamples = new ConcurrentQueue<long>();
        var eventSamples = new ConcurrentQueue<long>();
        var eventCount = 0;
        var counters = new PhaseCounters();
        long started = TimeProvider.System.GetTimestamp();
        await RunPhaseAsync(
            client,
            url,
            authorization,
            body,
            options.Concurrency,
            options.Requests,
            options.DurationSeconds,
            samples,
            ttfbSamples,
            eventSamples,
            (value) => Interlocked.Add(ref eventCount, value),
            cancellationToken,
            counters,
            options.RequestTimeoutSeconds);
        double elapsedMs = (TimeProvider.System.GetTimestamp() - started) * TicksToMicroseconds / 1000.0;

        long[] measured = samples.ToArray();
        long[] ttfbMeasured = ttfbSamples.ToArray();
        long[] eventMeasured = eventSamples.ToArray();
        double[] micros = ToMicros(measured);
        Array.Sort(micros);

        return new LoadClientResult(
            options.Target,
            options.Url.ToString(),
            options.Concurrency,
            warmupCount,
            measured.Length,
            counters.Errors,
            counters.Timeouts,
            counters.ErrorSample,
            elapsedMs,
            elapsedMs <= 0.0 ? 0.0 : measured.Length * 1000.0 / elapsedMs,
            Percentile(micros, 0.0),
            Mean(micros),
            Percentile(micros, 0.50),
            Percentile(micros, 0.99),
            Percentile(micros, 1.0),
            micros,
            ToMicros(ttfbMeasured),
            ToMicros(eventMeasured),
            Volatile.Read(ref eventCount));
    }

    private static double[] ToMicros(long[] ticks)
    {
        var micros = new double[ticks.Length];

        for (int i = 0; i < ticks.Length; i++)
        {
            micros[i] = ticks[i] * TicksToMicroseconds;
        }

        return micros;
    }

    private static async Task<int> RunPhaseAsync(
        HttpClient client,
        string url,
        string? authorization,
        byte[] body,
        int concurrency,
        int count,
        double durationSeconds,
        ConcurrentQueue<long>? samples,
        ConcurrentQueue<long>? ttfbSamples,
        ConcurrentQueue<long>? eventSamples,
        Action<int>? addEvents,
        CancellationToken cancellationToken,
        PhaseCounters? counters = null,
        double requestTimeoutSeconds = 0)
    {
        long phaseStarted = TimeProvider.System.GetTimestamp();
        long deadlineTicks =
            durationSeconds > 0
                ? phaseStarted + (long)Math.Ceiling(durationSeconds * TimeProvider.System.TimestampFrequency)
                : long.MaxValue;
        int next = -1;
        int completed = 0;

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

                    if (durationSeconds > 0)
                    {
                        if (TimeProvider.System.GetTimestamp() >= deadlineTicks)
                        {
                            break;
                        }
                    }
                    else if (index >= count)
                    {
                        break;
                    }

                    Interlocked.Increment(ref completed);
                    long started = TimeProvider.System.GetTimestamp();

                    try
                    {
                        using CancellationTokenSource? requestDeadline =
                            requestTimeoutSeconds > 0
                                ? CancellationTokenSource.CreateLinkedTokenSource(token)
                                : null;
                        requestDeadline?.CancelAfter(TimeSpan.FromSeconds(requestTimeoutSeconds));
                        CancellationToken requestToken = requestDeadline?.Token ?? token;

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
                            requestToken);

                        await using Stream stream = await response.Content.ReadAsStreamAsync(requestToken);
                        var read = await ReadResponseAsync(stream, started, requestToken);

                        if (!response.IsSuccessStatusCode)
                        {
                            counters?.RecordError($"HTTP {(int)response.StatusCode}");
                            continue;
                        }

                        samples?.Enqueue(TimeProvider.System.GetTimestamp() - started);
                        if (ttfbSamples is not null && read.TtfbTicks is long ttfbTicks)
                        {
                            ttfbSamples.Enqueue(ttfbTicks);
                        }

                        if (eventSamples is not null)
                        {
                            foreach (long latency in read.EventLatenciesTicks)
                            {
                                eventSamples.Enqueue(latency);
                            }
                        }

                        addEvents?.Invoke(read.Events);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        // The phase deadline is not the reason: one request/stream outlived the bound.
                        counters?.RecordTimeout(
                            string.Create(CultureInfo.InvariantCulture, $"timeout after {requestTimeoutSeconds:0.#}s"));
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
                    {
                        counters?.RecordError(ex.Message);
                    }
                }
            });

        return completed;
    }

    private readonly record struct ResponseRead(long? TtfbTicks, List<long> EventLatenciesTicks, int Events);

    private static async Task<ResponseRead> ReadResponseAsync(
        Stream stream,
        long started,
        CancellationToken cancellationToken)
    {
        long? ttfbTicks = null;
        var eventLatencies = new List<long>();
        int events = 0;
        var decoder = Encoding.UTF8.GetDecoder();
        byte[] bytes = new byte[8192];
        char[] chars = new char[8192];
        var currentLine = new StringBuilder();
        var dataBuilder = new StringBuilder();

        void DispatchEvent()
        {
            if (dataBuilder.Length == 0)
            {
                return;
            }

            events++;
            long received = TimeProvider.System.GetTimestamp();
            string data = dataBuilder.ToString();
            dataBuilder.Clear();
            int search = 0;

            while (true)
            {
                int found = data.IndexOf(StampPrefix, search, StringComparison.Ordinal);

                if (found < 0)
                {
                    break;
                }

                int digitsStart = found + StampPrefix.Length;
                int suffixStart = digitsStart + StampDigits;

                if (suffixStart + StampSuffix.Length <= data.Length
                    && data.AsSpan(suffixStart, StampSuffix.Length).SequenceEqual(StampSuffix))
                {
                    if (long.TryParse(
                            data.AsSpan(digitsStart, StampDigits),
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out long sentTicks))
                    {
                        long elapsed = received - sentTicks;

                        if (elapsed >= 0)
                        {
                            eventLatencies.Add(elapsed);
                        }
                    }
                }

                search = digitsStart;
            }
        }

        void ProcessLine(bool endOfStream)
        {
            int length = currentLine.Length;

            if (!endOfStream && length > 0 && currentLine[length - 1] == '\r')
            {
                currentLine.Length = length - 1;
                length--;
            }

            if (length == 0)
            {
                if (!endOfStream)
                {
                    DispatchEvent();
                }

                return;
            }

            if (length >= 5)
            {
                // `data:` or `data: ` SSE field line.
                ReadOnlySpan<char> prefix = currentLine.ToString().AsSpan();

                if (prefix.StartsWith("data:", StringComparison.Ordinal))
                {
                    if (dataBuilder.Length > 0)
                    {
                        dataBuilder.Append('\n');
                    }

                    int contentStart = 5;

                    if (contentStart < length && prefix[contentStart] == ' ')
                    {
                        contentStart++;
                    }

                    for (int i = contentStart; i < length; i++)
                    {
                        dataBuilder.Append(prefix[i]);
                    }
                }
            }

            currentLine.Clear();
        }

        while (true)
        {
            int read = await stream.ReadAsync(bytes.AsMemory(), cancellationToken);

            if (read == 0)
            {
                break;
            }

            ttfbTicks ??= TimeProvider.System.GetTimestamp() - started;
            int count = decoder.GetChars(bytes, 0, read, chars, 0);

            for (int i = 0; i < count; i++)
            {
                char ch = chars[i];

                if (ch == '\n')
                {
                    ProcessLine(false);
                }
                else
                {
                    currentLine.Append(ch);
                }
            }
        }

        if (currentLine.Length > 0)
        {
            ProcessLine(true);
        }

        if (dataBuilder.Length > 0)
        {
            DispatchEvent();
        }

        return new ResponseRead(ttfbTicks, eventLatencies, events);
    }

    private static double Mean(double[] sorted)
    {
        if (sorted.Length == 0)
        {
            return 0.0;
        }

        double total = 0.0;
        foreach (double value in sorted)
        {
            total += value;
        }

        return total / sorted.Length;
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
        private int _timeouts;
        private string? _errorSample;

        public int Errors => Volatile.Read(ref _errors);

        public int Timeouts => Volatile.Read(ref _timeouts);

        public string? ErrorSample => Volatile.Read(ref _errorSample);

        public void RecordError(string message)
        {
            Interlocked.Increment(ref _errors);
            Interlocked.CompareExchange(ref _errorSample, message, null);
        }

        public void RecordTimeout(string message)
        {
            Interlocked.Increment(ref _timeouts);
            RecordError(message);
        }
    }
}
