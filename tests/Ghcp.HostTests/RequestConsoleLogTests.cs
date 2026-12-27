using System.Diagnostics;
using System.Text;
using Ghcp.Features.RequestActivity;
using Ghcp.Features.RequestConsoleLog;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.MockUpstream;
using Microsoft.Extensions.DependencyInjection;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class RequestConsoleLogTests
{
    private sealed class CaptureWriter : TextWriter
    {
        private readonly StringBuilder _text = new();
        private readonly Lock _gate = new();

        public override Encoding Encoding => Encoding.UTF8;

        public string Text
        {
            get
            {
                lock (_gate)
                {
                    return _text.ToString();
                }
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _text.Clear();
            }
        }

        public override void Write(char value)
        {
            lock (_gate)
            {
                _text.Append(value);
            }
        }

        public override void Write(string? value)
        {
            lock (_gate)
            {
                _text.Append(value);
            }
        }

        public override void WriteLine(string? value)
        {
            lock (_gate)
            {
                _text.Append(value).Append('\n');
            }
        }

        public override void WriteLine()
        {
            lock (_gate)
            {
                _text.Append('\n');
            }
        }
    }

    private static RequestActivityStore Store(TestApp app) => app.Services.GetRequiredService<RequestActivityStore>();

    private static async Task<string> WaitForTextAsync(CaptureWriter writer, CancellationToken ct)
    {
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            string text = writer.Text;
            if (text.Length > 0)
            {
                return text;
            }

            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(3))
            {
                throw new InvalidOperationException("expected console output");
            }

            await Task.Yield();
        }
    }

    private static async Task<ObservedRequest> WaitForRecentAsync(TestApp app, CancellationToken ct)
    {
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            RequestActivitySnapshot snapshot = Store(app).Snapshot();
            if (snapshot.Recent.Count > 0)
            {
                return snapshot.Recent[0];
            }

            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(3))
            {
                throw new InvalidOperationException("expected a recent request record");
            }

            await Task.Yield();
        }
    }

    private static Task<HttpResponseMessage> SendS1Async(TestApp app, string? callerId, CancellationToken ct)
    {
        byte[] requestBytes = File.ReadAllBytes(Path.Combine(app.ScenariosDirectory, "s1", "request.json"));
        var request = new HttpRequestMessage(HttpMethod.Post, "/chat/completions")
        {
            Content = new ByteArrayContent(requestBytes),
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        if (callerId is not null)
        {
            request.Headers.TryAddWithoutValidation("x-request-id", callerId);
        }

        return app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static async Task SendMalformedAsync(TestApp app, CancellationToken ct)
    {
        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Post, "/chat/completions", "{bad", ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
    }

    [Test]
    public async Task SuccessLoggedOnlyAtDebug(CancellationToken ct)
    {
        var quietOut = new CaptureWriter();
        var quietErr = new CaptureWriter();
        await using (TestApp quiet = await HostFixture.StartAsync(verbose: false, consoleOut: quietOut, consoleError: quietErr))
        {
            using HttpResponseMessage response = await SendS1Async(quiet, null, ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            await WaitForRecentAsync(quiet, ct);
            await Assert.That(quietOut.Text).IsEqualTo(string.Empty);
            await Assert.That(quietErr.Text).IsEqualTo(string.Empty);
        }

        var verboseOut = new CaptureWriter();
        var verboseErr = new CaptureWriter();
        await using TestApp verbose = await HostFixture.StartAsync(verbose: true, consoleOut: verboseOut, consoleError: verboseErr);
        using HttpResponseMessage logged = await SendS1Async(verbose, null, ct);
        await Assert.That((int)logged.StatusCode).IsEqualTo(200);
        string line = await WaitForTextAsync(verboseOut, ct);
        await Assert.That(line.StartsWith("<- POST /chat/completions 200 ", StringComparison.Ordinal)).IsTrue();
        await Assert.That(verboseErr.Text).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task ClientErrorLoggedAtWarn(CancellationToken ct)
    {
        var stdout = new CaptureWriter();
        var stderr = new CaptureWriter();
        await using TestApp app = await HostFixture.StartAsync(consoleOut: stdout, consoleError: stderr);
        await SendMalformedAsync(app, ct);
        string line = await WaitForTextAsync(stderr, ct);
        await Assert.That(line.StartsWith("<- POST /chat/completions 400 ", StringComparison.Ordinal)).IsTrue();
        await Assert.That(stdout.Text).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task ServerErrorLoggedAtError(CancellationToken ct)
    {
        var stdout = new CaptureWriter();
        var stderr = new CaptureWriter();
        await using TestApp app = await HostFixture.StartAsync(
            consoleOut: stdout,
            consoleError: stderr,
            upstreamQueueMaxRetries: 0,
            wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler(async (request, token) =>
                {
                    if (request.RequestUri?.AbsolutePath == "/chat/completions")
                    {
                        return new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError)
                        {
                            Content = new StringContent("raw upstream failure", Encoding.UTF8, "text/plain"),
                        };
                    }

                    return await invoker.SendAsync(request, token);
                });
            });
        using HttpResponseMessage response = await SendS1Async(app, null, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(500);
        string line = await WaitForTextAsync(stderr, ct);
        await Assert.That(line.StartsWith("<- POST /chat/completions 500 ", StringComparison.Ordinal)).IsTrue();
        await Assert.That(stdout.Text).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task PathQueryAndModelTraceFormat(CancellationToken ct)
    {
        var stdout = new CaptureWriter();
        var stderr = new CaptureWriter();
        await using TestApp app = await HostFixture.StartAsync(verbose: true, consoleOut: stdout, consoleError: stderr);
        app.Control.SetScript(
            MockEndpointMap.ChatPath,
            new MockScriptStep(
                Headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["content-type"] = "application/json" },
                Body: """{"id":"completion","object":"chat.completion","model":"served","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}"""));
        using HttpResponseMessage response = await SendAsync(
            app,
            HttpMethod.Post,
            "/chat/completions?x=1&y=two",
            """{"model":"claude-opus-5-5","messages":[{"role":"user","content":"hi"}]}""",
            ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        string line = await WaitForTextAsync(stdout, ct);
        await Assert.That(line.StartsWith("<- POST /chat/completions?x=1&y=two 200 ", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Contains(" model=claude-opus-5-5 -[AUTO_CORRECT]-> claude-opus-5.5", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Contains(" rid=", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Contains(" account=", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task SanitizedCallerAndAccountNames(CancellationToken ct)
    {
        var stdout = new CaptureWriter();
        var stderr = new CaptureWriter();
        await using TestApp app = await HostFixture.StartAsync(verbose: true, consoleOut: stdout, consoleError: stderr);
        using HttpResponseMessage response = await SendS1Async(app, "bad caller<tag>", ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        string line = await WaitForTextAsync(stdout, ct);
        await Assert.That(line.Contains("callerRid=bad_caller_tag_", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Contains("bad caller", StringComparison.Ordinal)).IsFalse();

        ObservedRequest record = await WaitForRecentAsync(app, ct);
        var writer = new RequestConsoleLogWriter(TextWriter.Null, TextWriter.Null, verbose: true);
        string formatted = writer.FormatRequestLine(record, "POST", "http://localhost/v1/messages?q=1", "bad caller<tag>", "team one/bad!");
        await Assert.That(formatted.Contains("account=team_one_bad_", StringComparison.Ordinal)).IsTrue();
        await Assert.That(formatted.Contains("callerRid=bad_caller_tag_", StringComparison.Ordinal)).IsTrue();
        await Assert.That(formatted.Contains("team one", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task LogReadsCompletedRecord(CancellationToken ct)
    {
        var stdout = new CaptureWriter();
        var stderr = new CaptureWriter();
        await using TestApp app = await HostFixture.StartAsync(verbose: true, consoleOut: stdout, consoleError: stderr);
        app.Control.SetScript(
            MockEndpointMap.ChatPath,
            new MockScriptStep(
                Headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["content-type"] = "application/json" },
                Body: """{"id":"completion","object":"chat.completion","model":"served","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}"""));
        using HttpResponseMessage response = await SendAsync(
            app,
            HttpMethod.Post,
            "/chat/completions",
            """{"model":"claude-opus-5-5","messages":[{"role":"user","content":"hi"}]}""",
            ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        ObservedRequest record = await WaitForRecentAsync(app, ct);
        string line = await WaitForTextAsync(stdout, ct);
        string rid = record.RequestId[..8];
        await Assert.That(line.Contains($" rid={rid}", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Contains($" {record.Status} ", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Contains("model=claude-opus-5-5 -[AUTO_CORRECT]-> claude-opus-5.5", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Contains($"endpoint={record.Endpoint}", StringComparison.Ordinal)).IsFalse();
        await Assert.That(line.Contains(record.Endpoint, StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task AbsentConsoleWriterSuppressesAccessLogButStillRecordsStore(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(verbose: true, consoleOut: null, consoleError: null);
        using HttpResponseMessage response = await SendS1Async(app, null, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        ObservedRequest record = await WaitForRecentAsync(app, ct);
        await Assert.That(record.State).IsEqualTo(ObservedRequestState.Completed);
        var silent = new RequestConsoleLogWriter(null, null, verbose: true);
        silent.WriteRequest(record, "POST", "http://localhost/chat/completions", null, null);
        await Assert.That(Store(app).Snapshot().Recent.Count).IsEqualTo(1);
    }

    [Test]
    public async Task DashboardRequestsExcludedFromConsoleLog(CancellationToken ct)
    {
        var stdout = new CaptureWriter();
        var stderr = new CaptureWriter();
        await using TestApp app = await HostFixture.StartAsync(verbose: true, consoleOut: stdout, consoleError: stderr);
        foreach (string path in new[] { "/dashboard/api/overview", "/dashboard/api/requests", "/dashboard/api/models", "/dashboard/api/behavior" })
        {
            using HttpResponseMessage response = await SendAsync(app, HttpMethod.Get, path, null, ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(path);
        }

        await Assert.That(stdout.Text).IsEqualTo(string.Empty);
        await Assert.That(stderr.Text).IsEqualTo(string.Empty);
        RequestActivitySnapshot snapshot = Store(app).Snapshot();
        await Assert.That(snapshot.Active).IsEmpty();
        await Assert.That(snapshot.Recent).IsEmpty();
    }

    [Test]
    public async Task RoutineRecoverySuppressed(CancellationToken ct)
    {
        var writer = new StringWriter();
        var log = new RecoveryEventLog(writer);
        foreach (RecoveryEvent routine in new[]
        {
            new RecoveryEvent { RequestId = "123456789", Event = "cooldown", Status = 429, Decision = "cooldown" },
            new RecoveryEvent { RequestId = "123456789", Event = "grant", QueueWaitMs = 0, Decision = "grant" },
            new RecoveryEvent { RequestId = "123456789", Event = "retry", Status = 529, Decision = "retry" },
        })
        {
            log.Write(routine);
        }

        await Assert.That(writer.ToString()).IsEqualTo(string.Empty);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task NonRoutineRecoveryLineSanitizedAndBounded(CancellationToken ct)
    {
        var writer = new StringWriter();
        var log = new RecoveryEventLog(writer);
        log.Write(new RecoveryEvent
        {
            RequestId = "1234567890abcdef",
            Event = "admission",
            Decision = "admission",
            Status = 429,
            AccountName = "team one!\taccount",
            CallerRequestId = "bad caller<script>",
            EffectiveModel = "claude-opus-5.5",
            Scope = "account",
            RetryCount = 1,
            ConnectionClass = "connection-refused",
            QueueWaitMs = 1500,
            DelayMs = 250,
            DelaySource = "retry-after",
            ActiveSlots = 1,
            MaxSlots = 4,
            PendingDepth = 2,
            MaxPendingDepth = 5,
            RemainingBudgetMs = 59_000,
        });
        string line = writer.ToString().TrimEnd('\n');
        await Assert.That(line.StartsWith("Upstream rate limit admission", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Contains("account=team_one__account", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Contains('\n')).IsFalse();
        await Assert.That(line.Contains("rid=12345678", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Contains("wait=250ms", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Contains("queueWait=2s", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Contains("slots=1/4", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Contains("queue=2/5", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Contains("budget=59s", StringComparison.Ordinal)).IsTrue();
        await Assert.That(line.Length <= 512).IsTrue();
    }
}
