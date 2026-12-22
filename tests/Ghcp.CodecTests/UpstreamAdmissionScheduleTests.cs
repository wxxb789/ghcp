using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.Extensions.Logging;

namespace Ghcp.CodecTests;

public sealed class UpstreamAdmissionScheduleTests
{
    private const string ScheduleSuffix = ".schedule.json";
    private static string Root => FixtureJson.FixtureDirectory("UpstreamAdmission");

    public static IEnumerable<string> Schedules() => Directory.EnumerateFiles(Root, "*" + ScheduleSuffix)
        .Order(StringComparer.Ordinal).Select(path => Path.GetFileName(path)[..^ScheduleSuffix.Length]);

    [Test, MethodDataSource(nameof(Schedules)), Timeout(10_000)]
    public async Task EveryStepMatchesThePinnedQueueEventLog(string schedule, CancellationToken ct)
    {
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(Root, schedule + ".meta.json"));
        using JsonDocument steps = FixtureJson.ReadDocument(Path.Combine(Root, schedule + ScheduleSuffix));
        using JsonDocument oracle = FixtureJson.ReadDocument(Path.Combine(Root, schedule + ".oracle.json"));
        string? difference = Replay(meta.RootElement, steps.RootElement, oracle.RootElement, ct);
        await Assert.That(difference).IsNull().Because(difference ?? schedule);
    }

    private static string? Replay(JsonElement meta, JsonElement steps, JsonElement oracle, CancellationToken ct)
    {
        using var run = new ScheduleRun(meta);
        if (steps.GetArrayLength() != oracle.GetArrayLength())
        {
            return "A schedule must have exactly one oracle event list per step.";
        }

        int i = 0;
        foreach (JsonElement step in steps.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            JsonArray observed = run.Step(step);
            JsonNode? expected = JsonNode.Parse(oracle[i].GetRawText());
            if (!JsonNode.DeepEquals(observed, expected))
            {
                return $"Step {i} {step.GetRawText()}:\nExpected {expected?.ToJsonString()}\nObserved {observed.ToJsonString()}";
            }
            i++;
        }

        run.AssertSettled();
        return null;
    }

    private sealed class ScheduleRun : IUpstreamAdmissionObserver, ILogger<UpstreamDispatcher>, IHttpClientFactory, IDisposable
    {
        private const string Success = """{"ok":true}""";
        private const string SchedulePath = "/schedule/";
        private readonly DeterministicTaskScheduler _scheduler = new();
        private readonly ScheduleClock _clock;
        private readonly UpstreamAdmissionQueue _queue;
        private readonly UpstreamDispatcher _dispatcher;
        private readonly HttpClient _client;
        private readonly Dictionary<string, Running> _requests = new(StringComparer.Ordinal);
        private readonly Dictionary<long, Running> _requestBySequence = [];
        private readonly Dictionary<string, string> _requestIds = new(StringComparer.Ordinal);
        private readonly List<JsonObject> _events = [];
        private readonly AsyncLocal<Running?> _dispatching = new();

        public ScheduleRun(JsonElement meta)
        {
            _clock = new ScheduleClock(meta.GetProperty("startTime").GetDateTimeOffset(), _scheduler);
            _queue = new UpstreamAdmissionQueue(_clock, Number("concurrency"), Number("maxQueueDepth"), this);
            _client = new HttpClient(new ScriptedHandler(this)) { Timeout = Timeout.InfiniteTimeSpan };
            double random = meta.GetProperty("random").GetDouble();
            _dispatcher = new UpstreamDispatcher(this, CopilotHeaders.FallbackEditorVersion, _clock, _queue,
                new UpstreamRecoveryOptions(Number("maxRetries"), Duration("recoveryBudgetMs"), Duration("baseDelayMs"), Duration("maxDelayMs"), () => random),
                upstreamTimeout: TimeSpan.Zero, logger: this);

            int Number(string name) => meta.GetProperty(name).GetInt32();
            TimeSpan Duration(string name) => TimeSpan.FromMilliseconds(Number(name));
        }

        public JsonArray Step(JsonElement step)
        {
            _events.Clear();
            _scheduler.Run(() =>
            {
                switch (step.GetProperty("op").GetString())
                {
                    case "dispatch":
                        string id = step.GetProperty("id").GetString()!;
                        var request = new Running(id, step.GetProperty("outcomes"), _clock.GetUtcNow().AddHours(1),
                            step.TryGetProperty("stream", out JsonElement stream) && stream.GetBoolean());
                        _requests.Add(id, request);
                        request.Dispatch = _scheduler.Start(() => DispatchAsync(step, request));
                        break;
                    case "abort":
                        _requests[step.GetProperty("id").GetString()!].Abort.Cancel();
                        break;
                    case "release":
                        _requests[step.GetProperty("id").GetString()!].Release();
                        break;
                    case "advance":
                        _clock.AdvanceToQuiescence(step.GetProperty("ms").GetInt32());
                        break;
                    case "snapshot":
                        UpstreamAdmissionSnapshot snapshot = _queue.Snapshot();
                        JsonObject record = Event("snapshot");
                        record["active"] = snapshot.Active;
                        record["concurrency"] = snapshot.Concurrency;
                        record["pending"] = snapshot.Pending;
                        record["maxPending"] = snapshot.MaxPending;
                        record["accountCooldown"] = snapshot.AccountCooldown;
                        record["modelCooldowns"] = snapshot.ModelCooldowns;
                        break;
                    default:
                        throw new InvalidOperationException("Unknown schedule operation: " + step.GetRawText());
                }
                _scheduler.Pump();
                _clock.AdvanceToQuiescence(0);
            });

            return new JsonArray(_events.OrderBy(e => e["kind"]!.GetValue<string>() == "grant" ? 0 : 1)
                .ThenBy(e => e["sequence"]?.GetValue<long>() ?? e["t"]!.GetValue<long>())
                .ThenBy(e => e["id"]?.GetValue<string>(), StringComparer.Ordinal)
                .ThenBy(e => e["attempt"]?.GetValue<int>() ?? 0)
                .ToArray<JsonNode?>());
        }

        public void AssertSettled()
        {
            _scheduler.AssertPumpThread();
            foreach (Running request in _requests.Values)
            {
                if (!request.Dispatch.IsCompleted)
                {
                    throw new InvalidOperationException("Schedule left a pending dispatch: " + request.Id);
                }
                request.Dispatch.GetAwaiter().GetResult();
            }
        }

        public void OnEvent(AdmissionEvent admissionEvent)
        {
            _scheduler.AssertPumpThread();
            long sequence = admissionEvent.RequestSequence;
            if (sequence == 0)
            {
                return;
            }
            if (!_requestBySequence.TryGetValue(sequence, out Running? request))
            {
                request = _dispatching.Value ?? throw new InvalidOperationException("An admission event had no request context.");
                _requestBySequence.Add(sequence, request);
            }
            if (admissionEvent.Kind == AdmissionEventKind.Granted)
            {
                JsonObject record = Event("grant", request, request.Attempt + 1);
                record["sequence"] = admissionEvent.GrantSequence;
            }
        }

        private async Task DispatchAsync(JsonElement step, Running request)
        {
            _dispatching.Value = request;
            bool fallback = step.TryGetProperty("fallbackAttempt", out JsonElement flag) && flag.GetBoolean();
            string payload = request.Streams ? $$"""{"input":"{{request.Id}}","stream":true}""" : $$"""{"input":"{{request.Id}}"}""";
            var attempt = new UpstreamAttempt(request, HttpMethod.Post, SchedulePath + request.Id,
                Encoding.UTF8.GetBytes(payload), null,
                Enum.Parse<UpstreamRetryClass>(step.GetProperty("retryClass").GetString()!),
                step.TryGetProperty("model", out JsonElement model) ? model.GetString() : null,
                FallbackAttempt: fallback, DefaultError: "Schedule fetch failed");
            try
            {
                UpstreamExchange exchange = await _dispatcher.SendAsync(attempt, request.Abort.Token);
                request.Exchange = exchange;
                // Reading exactly one prefix without observing EOF keeps the admission slot held.
                Stream body = await exchange.Response.Content.ReadAsStreamAsync(exchange.Token);
                request.Body = body;
                byte[] bytes = new byte[request.SuccessBody.Length];
                await body.ReadExactlyAsync(bytes, exchange.Token);
                Settle(request, (int)exchange.Response.StatusCode, Header(exchange.Response.Headers, "retry-after"), Encoding.UTF8.GetString(bytes));
                if (request.ReleaseRequested)
                {
                    request.Release();
                }
            }
            catch (OperationCanceledException) when (request.Abort.IsCancellationRequested)
            {
                Event("settle", request)["error"] = "abort";
            }
            catch (FallbackCooldownException)
            {
                Event("settle", request)["error"] = "fallback-cooldown";
            }
            catch (Exception error) when (error is ProxyErrorException or UpstreamFailureException or TerminalCapacityException)
            {
                ProxyError mapped = ProxyErrorMapping.Map(error)!;
                Settle(request, mapped.HttpStatus, mapped.RetryAfter,
                    Encoding.UTF8.GetString(mapped.UpstreamBody ?? ProxyErrorBody.Encode(mapped, ProxyErrorBody.TypeFor(mapped))));
            }
            catch (HttpRequestException error) when (error.InnerException is SocketException)
            {
                Event("settle", request)["error"] = ((SocketException)error.InnerException!).SocketErrorCode switch
                {
                    SocketError.ConnectionRefused => "refused",
                    SocketError.HostNotFound => "dns",
                    SocketError.ConnectionReset => "reset",
                    _ => throw new InvalidOperationException("Unexpected socket error", error),
                };
            }
            catch (Exception error) when (ProxyErrorMapping.IsTimeoutLike(error))
            {
                Event("settle", request)["error"] = "timeout";
            }
        }

        private void Settle(Running request, int status, string? retryAfter, string body)
        {
            JsonObject record = Event("settle", request);
            record["status"] = status;
            record["retryAfter"] = retryAfter;
            record["body"] = body;
        }

        private JsonObject Event(string kind, Running? request = null, int? attempt = null)
        {
            _scheduler.AssertPumpThread();
            var record = new JsonObject { ["kind"] = kind, ["t"] = _clock.Milliseconds };
            if (request is not null)
            {
                record["id"] = request.Id;
                record["attempt"] = attempt ?? request.Attempt;
            }
            _events.Add(record);
            return record;
        }

        private async Task<HttpResponseMessage> FetchAsync(HttpRequestMessage message, CancellationToken ct)
        {
            _scheduler.AssertPumpThread();
            Running request = _requests[message.RequestUri!.AbsolutePath[SchedulePath.Length..]];
            string requestId = Header(message.Headers, "x-request-id") ?? throw new InvalidOperationException("Missing request id");
            if (!_requestIds.TryGetValue(requestId, out string? equalityClass))
            {
                equalityClass = $"rid#{_requestIds.Count + 1}";
                _requestIds.Add(requestId, equalityClass);
            }
            JsonElement outcome = request.Outcomes[request.Attempt++];
            JsonObject record = Event("fetch", request);
            record["rid"] = equalityClass;
            record["bearer"] = Header(message.Headers, "authorization");
            record["body"] = await message.Content!.ReadAsStringAsync(ct);
            // Bun's fetcher resumes after awaiting Request.text(), even if the
            // bytes are ready. Start all co-granted fetches before delivering headers.
            await _scheduler.DeferTransportAsync(1).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (outcome.TryGetProperty("error", out JsonElement error))
            {
                switch (error.GetString())
                {
                    case "refused": throw SocketFailure(SocketError.ConnectionRefused);
                    case "dns": throw SocketFailure(SocketError.HostNotFound);
                    case "reset": throw SocketFailure(SocketError.ConnectionReset);
                    case "timeout": throw new TaskCanceledException("schedule timeout", new TimeoutException());
                    case "hang": return await AwaitBlockedTransportAsync(ct).ConfigureAwait(false);
                    default: throw new InvalidOperationException("Unknown scripted failure: " + error.GetString());
                }
            }

            int status = outcome.GetProperty("status").GetInt32();
            string body = status == 200 ? request.SuccessBody : string.Create(CultureInfo.InvariantCulture, $$$"""{"error":{"message":"upstream {{{status}}}","type":"fixture_error"}}""");
            string mediaType = status == 200 && request.Streams ? "text/event-stream" : "application/json";
            var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new ScriptedContent(_scheduler, body, mediaType) };
            if (outcome.TryGetProperty("retryAfter", out JsonElement retryAfter))
            {
                response.Headers.TryAddWithoutValidation("retry-after", retryAfter.GetString());
            }
            if (outcome.TryGetProperty("date", out JsonElement date))
            {
                response.Headers.TryAddWithoutValidation("date", date.GetString());
            }
            return response;
        }

        private static async Task<HttpResponseMessage> AwaitBlockedTransportAsync(CancellationToken ct)
        {
            var pending = new TaskCompletionSource<HttpResponseMessage>();
            using CancellationTokenRegistration registration = ct.UnsafeRegister(static (state, token) =>
                DeterministicTaskScheduler.CompleteTransport(() => ((TaskCompletionSource<HttpResponseMessage>)state!).TrySetCanceled(token)), pending);
            return await pending.Task.ConfigureAwait(false);
        }

        private static HttpRequestException SocketFailure(SocketError code) => new("schedule transport failure", new SocketException((int)code));

        private static string? Header(System.Net.Http.Headers.HttpHeaders headers, string name) =>
            headers.NonValidated.TryGetValues(name, out var values) ? values.ToString() : null;

        public HttpClient CreateClient(string name) => _client;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel != LogLevel.Warning || eventId.Name != "UpstreamRetry" || state is not IReadOnlyList<KeyValuePair<string, object?>> values)
            {
                throw new InvalidOperationException($"Unexpected log event {eventId.Name}: {formatter(state, exception)}");
            }

            var request = _dispatching.Value ?? throw new InvalidOperationException("A retry warning had no request context.");
            JsonObject record = Event("warning", request);
            record["message"] = formatter(state, exception);
            record["statusLabel"] = Field<string>("Status");
            record["method"] = Field<string>("Method");
            record["path"] = Field<string>("Path");
            record["duration"] = Field<string>("Duration");
            record["retryCount"] = Field<int>("Attempt");
            record["retryLimit"] = Field<int>("Limit");

            T Field<T>(string name) => (T)values.First(pair => pair.Key == name).Value!;
        }

        public void Dispose()
        {
            _scheduler.Run(() =>
            {
                foreach (Running request in _requests.Values)
                {
                    request.Abort.Cancel();
                    request.Exchange?.Dispose();
                    request.Abort.Dispose();
                }
                _queue.Dispose();
                _client.Dispose();
            });
        }

        private sealed class ScriptedHandler(ScheduleRun run) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                run.FetchAsync(request, cancellationToken);
        }

        private sealed class ScriptedContent : HttpContent
        {
            private readonly DeterministicTaskScheduler _scheduler;
            private readonly byte[] _body;

            public ScriptedContent(DeterministicTaskScheduler scheduler, string body, string mediaType)
            {
                _scheduler = scheduler;
                _body = Encoding.UTF8.GetBytes(body);
                Headers.ContentType = new(mediaType);
            }

            protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
                SerializeToStreamAsync(stream, context, CancellationToken.None);

            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
            {
                // Response.text() takes a separate promise turn, and its caller
                // resumes after it. A co-granted capacity response can install a
                // cooldown before this body is consumed and its lease is released.
                await _scheduler.DeferTransportAsync(2).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                stream.Write(_body);
            }

            protected override bool TryComputeLength(out long length)
            {
                length = _body.Length;
                return true;
            }
        }

        private sealed class Running(string id, JsonElement outcomes, DateTimeOffset expires, bool streams) : IUpstreamBearerSource
        {
            private static readonly Uri Api = new("http://127.0.0.1/");
            public string Id { get; } = id;
            public JsonElement Outcomes { get; } = outcomes;
            public bool Streams { get; } = streams;
            public string SuccessBody => Streams ? "data: " + Success + "\n\n" : Success;
            public CancellationTokenSource Abort { get; } = new();
            public int Attempt { get; set; }
            public UpstreamExchange? Exchange { get; set; }
            public Stream? Body { get; set; }
            public Task Dispatch { get; set; } = Task.CompletedTask;
            public bool ReleaseRequested { get; private set; }
            public string CurrentToken { get; private set; } = "schedule-token";

            public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) =>
                ValueTask.FromResult(new UpstreamBearer(Api, CurrentToken, expires));

            public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken)
            {
                CurrentToken = "schedule-refreshed";
                return ValueTask.FromResult<UpstreamBearer?>(new UpstreamBearer(Api, CurrentToken, expires));
            }

            public void Release()
            {
                ReleaseRequested = true;
                if (Exchange is { } exchange)
                {
                    // An aborted exchange has already torn its body down; otherwise the scripted
                    // body must be fully consumed before the slot is returned.
                    if (Body is { } body && ErrsAfterScriptedBody(body))
                    {
                        throw new InvalidOperationException("Unexpected trailing bytes in a scripted body.");
                    }

                    exchange.Dispose();
                    Body = null;
                }
            }

            private static bool ErrsAfterScriptedBody(Stream body)
            {
                try
                {
                    return body.ReadByte() != -1;
                }
                catch (ObjectDisposedException)
                {
                    return false;
                }
            }
        }
    }
}
