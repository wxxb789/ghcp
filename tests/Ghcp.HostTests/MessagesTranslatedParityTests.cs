using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Hosting;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Sse;
using Ghcp.Kernel.Wire;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class MessagesTranslatedParityTests
{
    private const string ChatResponse = """{"id":"completion","model":"served","choices":[{"index":0,"message":{"role":"assistant","content":"answer"},"finish_reason":"stop"}],"usage":{"prompt_tokens":12,"completion_tokens":3,"prompt_tokens_details":{"cached_tokens":2}}}""";
    private const string NativeResponse = """{"type":"message","id":"native","content":[]}""";
    private const string ResponsesResponse = """{"id":"resp-parity","object":"response","status":"completed","model":"served","output":[{"type":"message","content":[{"type":"output_text","text":"answer"}]}],"usage":{"input_tokens":12,"output_tokens":3,"input_tokens_details":{"cached_tokens":2}}}""";

    private static JsonDocument ReadSelectionOracle() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(
        HostFixture.RepoRoot(), "tests", "Ghcp.CodecTests", "Fixtures", "WireSelection", "messages.oracle.json")));

    public static IEnumerable<int> RouteRows()
    {
        using JsonDocument oracle = ReadSelectionOracle();
        for (int index = 0; index < oracle.RootElement.GetArrayLength(); index++)
        {
            if (index != MessagesTranslatedParityDispatchTests.UnknownModelRow)
            {
                yield return index;
            }
        }
    }

    [Test, MethodDataSource(nameof(RouteRows)), Timeout(10_000)]
    public Task SelectionDispatchesOnTheExpectedWireOrRejectsBeforeDispatch(int index, CancellationToken ct) =>
        AssertSelectionAsync(index, ct);

    internal static async Task AssertSelectionAsync(int index, CancellationToken ct)
    {
        using JsonDocument oracle = ReadSelectionOracle();
        JsonElement row = oracle.RootElement[index];
        string? wire = row.GetProperty("ghcProxyPath").GetString();
        JsonElement error = row.GetProperty("oracleBody");
        foreach (JsonElement delta in row.GetProperty("deltas").EnumerateArray())
        {
            switch (delta.GetProperty("id").GetString())
            {
                case "messages-family-native":
                    wire = "/v1/messages";
                    break;
            }
        }

        int calls = 0;
        string? actualPath = null;
        string? capturedBody = null;
        string? capturedInitiator = null;
        await using TestApp app = await HostFixture.StartAsync(
            modelsBody: "{\"data\":" + row.GetProperty("catalog").GetRawText() + "}",
            wrapPrimary: inner => new DelegateHttpHandler(async (request, token) =>
            {
                string? path = request.RequestUri?.AbsolutePath;
                if (path is not (MockEndpointMap.ChatPath or MockEndpointMap.MessagesPath or "/responses"))
                {
                    using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                    return await invoker.SendAsync(request, token);
                }

                Interlocked.Increment(ref calls);
                actualPath = path;
                capturedBody = await request.Content!.ReadAsStringAsync(token);
                capturedInitiator = request.Headers.GetValues("X-Initiator").Single();
                return JsonResponse(HttpStatusCode.OK, path switch
                {
                    MockEndpointMap.MessagesPath => NativeResponse,
                    "/responses" => ResponsesResponse,
                    _ => ChatResponse,
                });
            }));

        using var content = new StringContent(row.GetProperty("input").GetRawText(), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await app.Client.PostAsync("/v1/messages", content, ct);
        int status = row.GetProperty("expectedStatus").GetInt32();
        string description = row.GetProperty("name").GetString()!;
        await Assert.That((int)response.StatusCode).IsEqualTo(status).Because(description);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        if (status != 200)
        {
            await Assert.That(calls).IsEqualTo(0).Because(description);
            await Assert.That(JsonElement.DeepEquals(body.RootElement, error)).IsTrue().Because(description);
            return;
        }

        await Assert.That(calls).IsEqualTo(1).Because(description);
        await Assert.That(actualPath).IsEqualTo(wire).Because(description);
        using JsonDocument upstream = JsonDocument.Parse(capturedBody!);
        await Assert.That(upstream.RootElement.GetProperty("model").GetString()).IsEqualTo(row.GetProperty("ghcProxyModel").GetString());
        if (wire == "/chat/completions")
        {
            await Assert.That(upstream.RootElement.TryGetProperty("max_tokens", out _)).IsFalse();
            await Assert.That(upstream.RootElement.GetProperty("max_completion_tokens").GetInt32())
                .IsEqualTo(row.GetProperty("input").GetProperty("max_tokens").GetInt32());
            await Assert.That(capturedInitiator).IsEqualTo("user");
            await Assert.That(body.RootElement.GetProperty("id").GetString()).IsEqualTo("completion");
            await Assert.That(body.RootElement.GetProperty("type").GetString()).IsEqualTo("message");
            await Assert.That(body.RootElement.GetProperty("content")[0].GetProperty("text").GetString()).IsEqualTo("answer");
            await Assert.That(body.RootElement.GetProperty("usage").GetProperty("input_tokens").GetInt32()).IsEqualTo(10);
        }
        else if (wire == "/responses")
        {
            // The selection oracle's inputs are a single user message, so the initiator is `user`.
            await Assert.That(capturedInitiator).IsEqualTo("user");
            await Assert.That(body.RootElement.GetProperty("id").GetString()).IsEqualTo("resp-parity");
            await Assert.That(body.RootElement.GetProperty("type").GetString()).IsEqualTo("message");
            await Assert.That(body.RootElement.GetProperty("content")[0].GetProperty("text").GetString()).IsEqualTo("answer");
            await Assert.That(body.RootElement.GetProperty("usage").GetProperty("input_tokens").GetInt32()).IsEqualTo(10);
        }
        else
        {
            await Assert.That(capturedInitiator).IsEqualTo("agent");
            await Assert.That(body.RootElement.GetProperty("id").GetString()).IsEqualTo("native");
        }
    }

    [Test, Arguments("service-tier"), Arguments("built-in"), Arguments("tool-addition-definition"),
     Arguments("format-before-tier"), Arguments("legacy-format"), Timeout(10_000)]
    public async Task RejectedTranslationNeverCallsChat(string name, CancellationToken ct)
    {
        int calls = 0;
        await using TestApp app = await HostFixture.StartAsync(wrapPrimary: inner => new DelegateHttpHandler(async (request, token) =>
        {
            if (request.RequestUri?.AbsolutePath is MockEndpointMap.ChatPath or MockEndpointMap.MessagesPath)
            {
                Interlocked.Increment(ref calls);
            }

            using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return await invoker.SendAsync(request, token);
        }));
        string fixture = Path.Combine(HostFixture.RepoRoot(), "tests", "Ghcp.CodecTests", "Fixtures", "AnthropicToChat", name);
        using JsonDocument oracle = JsonDocument.Parse(await File.ReadAllBytesAsync(fixture + ".oracle.json", ct));
        using JsonDocument meta = JsonDocument.Parse(await File.ReadAllBytesAsync(fixture + ".meta.json", ct));
        JsonElement expected = oracle.RootElement;
        foreach (JsonElement delta in meta.RootElement.GetProperty("deltas").EnumerateArray())
        {
            if (delta.GetProperty("id").GetString() == "legacy-upgrade")
            {
                expected = delta.GetProperty("patch")[0].GetProperty("value");
            }
        }

        using var request = new StringContent(await File.ReadAllTextAsync(fixture + ".in.json", ct), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await app.Client.PostAsync("/v1/messages", request, ct);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        await Assert.That(JsonElement.DeepEquals(body.RootElement, expected)).IsTrue();
        await Assert.That(calls).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task ToolReferenceRequiresConfiguredOptInBeforeDispatch(CancellationToken ct)
    {
        int calls = 0;
        await using TestApp app = await HostFixture.StartAsync(wrapPrimary: inner => new DelegateHttpHandler(async (request, token) =>
        {
            if (request.RequestUri?.AbsolutePath is MockEndpointMap.ChatPath or MockEndpointMap.MessagesPath)
            {
                Interlocked.Increment(ref calls);
            }

            using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return await invoker.SendAsync(request, token);
        }));
        const string body = """
            {"model":"claude-sonnet-5","max_tokens":32,"messages":[{"role":"user","content":[{"type":"tool_result","tool_use_id":"call-1","content":[{"type":"tool_reference","tool_name":"lookup"}]}]}]}
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await app.Client.PostAsync("/v1/messages", content, ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        using JsonDocument error = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        JsonElement payload = error.RootElement.GetProperty("error");
        await Assert.That(payload.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        JsonElement detail = payload.GetProperty("details")[0];
        await Assert.That(detail.GetProperty("path").GetRawText())
            .IsEqualTo("""["messages",0,"content",0,"content",0]""");
        await Assert.That(detail.GetProperty("message").GetString())
            .IsEqualTo("tool_reference blocks require acceptToolReference in config.json");
        await Assert.That(calls).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Arguments("rate-limit", 429, "rate_limit_error", "Failed to create chat completions"),
     Arguments("overloaded", 529, "overloaded_error", "Failed to create chat completions"),
     Arguments("timeout", 504, "timeout_error", "Upstream request timed out before a response was received."),
     Arguments("connection", 500, "error", "Connection refused (test)"), Timeout(10_000)]
    public async Task StreamingRequestWithUpstreamErrorReturnsJsonAfterCapacityRetry(
        string failure, int status, string type, string message, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero));
        int calls = 0;
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 1,
            wrapPrimary: inner => new DelegateHttpHandler(async (request, token) =>
        {
            if (request.RequestUri?.AbsolutePath == MockEndpointMap.ChatPath)
            {
                Interlocked.Increment(ref calls);
                return failure switch
                {
                    "timeout" => throw new TimeoutException(),
                    "connection" => throw new HttpRequestException("Connection refused (test)"),
                    _ => JsonResponse((HttpStatusCode)status, string.Empty),
                };
            }

            using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return await invoker.SendAsync(request, token);
        }));
        using var content = new StringContent(
            """{"model":"claude-sonnet-5","stream":true,"max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""",
            Encoding.UTF8, "application/json");
        long sequence = clock.TimerSequence;
        Task<HttpResponseMessage> pending = app.Client.PostAsync("/v1/messages", content, ct);
        int expectedCalls = 1;
        if (failure is "rate-limit" or "overloaded")
        {
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(2), sequence).WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(2));
            expectedCalls = 2;
        }

        using HttpResponseMessage response = await pending.WaitAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(status);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json");
        await Assert.That(calls).IsEqualTo(expectedCalls);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        await Assert.That(body.RootElement.GetProperty("type").GetString()).IsEqualTo("error");
        JsonElement error = body.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo(type);
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo(message);
    }

    [Test, Arguments(false), Arguments(true), Timeout(10_000)]
    public async Task DownstreamFlushCompletionAndCancelStopTranslatedUpstreamRead(bool canceled, CancellationToken ct)
    {
        const string first = "data: {\"id\":\"c\",\"model\":\"served\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"answer\"}}]}\n\n";
        using var upstream = new ChatReadProbe(Encoding.UTF8.GetBytes(first));
        await using TestApp app = await HostFixture.StartAsync(wrapPrimary: inner => new DelegateHttpHandler(async (request, token) =>
        {
            if (request.RequestUri?.AbsolutePath == MockEndpointMap.ChatPath)
            {
                var content = new StreamContent(upstream);
                content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }

            using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return await invoker.SendAsync(request, token);
        }));
        var runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/v1/messages";
        context.Request.ContentType = "application/json";
        context.RequestAborted = ct;
        using var requestBody = new MemoryStream(Encoding.UTF8.GetBytes(
            """{"model":"claude-sonnet-5","stream":true,"max_tokens":64,"messages":[{"role":"user","content":"hi"}]}"""));
        context.Request.Body = requestBody;
        var output = new ClosedFlushWriter(canceled);
        context.Features.Set<IHttpResponseBodyFeature>(new ClosedFlushBodyFeature(output));

        var lease = new RequestLeaseProbe();
        PatchOutcome outcome;
        try
        {
            outcome = await runner.ExecuteAsync(context, ClientProtocol.AnthropicMessages, lease.ReadAsync, ct)
                ?? throw new InvalidOperationException("Messages did not produce an outcome.");
        }
        finally
        {
            await context.Request.BodyReader.CompleteAsync();
        }

        await Assert.That(upstream.ReadCount).IsEqualTo(1);
        await Assert.That(upstream.Disposed).IsTrue();
        await Assert.That(() => lease.Lease!.Memory).Throws<ObjectDisposedException>();
        await Assert.That(output.FlushCount).IsEqualTo(1);
        await Assert.That(outcome.Effects.Contains("stream_upstream_failed")).IsFalse();
        await Assert.That(outcome.Effects.Contains("lossy_missing_finish_defaulted")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();

        using var frames = new SseFrameReader();
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(output.WrittenMemory));
        var events = new List<string?>();
        while (frames.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
        {
            events.Add(frame.Event);
        }

        await Assert.That(events.SequenceEqual(["message_start", "content_block_start", "content_block_delta"])).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task RunnerConsumesFragmentedRequestAndCommitsWithoutTheHandler(CancellationToken ct)
    {
        (WebApplication mock, TestServer upstream, _) = await HostFixture.StartMockAsync();
        try
        {
            string? captured = null;
            using var forwarding = new HttpMessageInvoker(upstream.CreateHandler());
            await using WebApplication ghcp = await GhcpApplication.CreateAsync(
                HostFixture.GhcpOptions(() => new DelegateHttpHandler(async (request, token) =>
                {
                    if (request.RequestUri?.AbsolutePath == MockEndpointMap.ChatPath)
                    {
                        captured = await request.Content!.ReadAsStringAsync(token);
                        return JsonResponse(HttpStatusCode.OK, ChatResponse);
                    }

                    return await forwarding.SendAsync(request, token);
                })),
                builder => builder.WebHost.UseTestServer(), ct);
            await ghcp.StartAsync(ct);

            var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1));
            using var response = new MemoryStream();
            var lease = new RequestLeaseProbe();
            var commit = new ResponseCommit(response, lease);
            var context = new DefaultHttpContext { RequestServices = ghcp.Services };
            context.Request.Method = HttpMethods.Post;
            context.Request.Path = "/v1/messages";
            context.Request.ContentType = "application/json";
            context.Features.Set<IRequestBodyPipeFeature>(new FragmentedMessagesBody(pipe.Reader));
            context.Features.Set<IHttpResponseBodyFeature>(commit);

            string[] fragments = ["{\"model\":\"claude-sonnet-5\",\"max_tokens\":0,", "\"messages\":[{\"role\":\"user\",\"content\":\"fragment", "ed request\"}]}"];
            Task producer = WriteFragmentsAsync(pipe.Writer, fragments, ct);
            try
            {
                var runner = ghcp.Services.GetRequiredService<GenerativePipelineRunner>();
                await runner.ExecuteAsync(context, ClientProtocol.AnthropicMessages, lease.ReadAsync, ct);
                await Assert.That(context.Response.StatusCode).IsEqualTo(200);
                await Assert.That(commit.CommittedLength).IsGreaterThan(0);
                await Assert.That(commit.CommittedLength).IsEqualTo(response.Length);
                await Assert.That(commit.LeasedBytesAtCommit).IsEqualTo(fragments.Sum(fragment => Encoding.UTF8.GetByteCount(fragment)))
                    .Because("the request buffer must remain leased through StartAsync");
                await Assert.That(() => lease.Lease!.Memory).Throws<ObjectDisposedException>();
                using JsonDocument sent = JsonDocument.Parse(captured!);
                await Assert.That(sent.RootElement.GetProperty("max_completion_tokens").GetInt32()).IsEqualTo(0);
                await Assert.That(sent.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()).IsEqualTo("fragmented request");
                using JsonDocument received = JsonDocument.Parse(response.ToArray());
                await Assert.That(received.RootElement.GetProperty("content")[0].GetProperty("text").GetString()).IsEqualTo("answer");
            }
            finally
            {
                await pipe.Reader.CompleteAsync();
                await producer;
            }
        }
        finally
        {
            await HostFixture.StopAsync(mock);
        }
    }

    [Test, Timeout(10_000)]
    public async Task LargeNativeMessagesRequestWithUnchangedBodyIsSentOverRealLoopback(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        await using CatalogProduct product = await CatalogProduct.StartAsync(mock.Url);
        using var client = new HttpClient { BaseAddress = new Uri(product.Url) };
        string payload = """
            {"model":"claude-opus-5.5","max_tokens":64,"messages":[{"role":"user","content":"@@CONTENT@@"}]}
            """;
        payload = payload.Replace("@@CONTENT@@", new string('x', 200_000), StringComparison.Ordinal);
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await client.PostAsync("/v1/messages", content, ct);

        byte[] responseBytes = await response.Content.ReadAsByteArrayAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(Encoding.UTF8.GetString(responseBytes));
        using JsonDocument body = JsonDocument.Parse(responseBytes);
        await Assert.That(body.RootElement.GetProperty("type").GetString()).IsEqualTo("message");
        await Assert.That(body.RootElement.GetProperty("id").GetString()?.Length ?? 0).IsGreaterThan(0);
        await Assert.That(mock.Control.GetPathCount(MockEndpointMap.MessagesPath)).IsEqualTo(1);
    }

    private static async Task WriteFragmentsAsync(PipeWriter writer, string[] fragments, CancellationToken ct)
    {
        try
        {
            foreach (string fragment in fragments)
            {
                FlushResult result = await writer.WriteAsync(Encoding.UTF8.GetBytes(fragment), ct);
                if (result.IsCompleted || result.IsCanceled)
                {
                    break;
                }
            }
        }
        finally
        {
            await writer.CompleteAsync();
        }
    }

    private sealed record FragmentedMessagesBody(PipeReader Reader) : IRequestBodyPipeFeature;

    private sealed class ResponseCommit(Stream body, RequestLeaseProbe lease) : StreamResponseBodyFeature(body)
    {
        public long CommittedLength { get; private set; }

        public int LeasedBytesAtCommit { get; private set; }

        public override async Task StartAsync(CancellationToken cancellationToken = default)
        {
            await base.StartAsync(cancellationToken);
            CommittedLength = Stream.Length;
            try
            {
                LeasedBytesAtCommit = lease.Lease!.Memory.Length;
            }
            catch (ObjectDisposedException)
            {
                LeasedBytesAtCommit = 0;
            }
        }
    }

    private sealed class RequestLeaseProbe
    {
        public RequestBufferLease? Lease { get; private set; }

        public async ValueTask<RequestBufferLease> ReadAsync(PipeReader reader, CancellationToken cancellationToken) =>
            Lease = await RequestBufferLease.ReadAsync(reader, cancellationToken);
    }

    private sealed class ChatReadProbe(byte[] firstFrame) : MemoryStream(firstFrame, writable: false)
    {
        public int ReadCount { get; private set; }

        public bool Disposed { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ++ReadCount == 1
                ? base.ReadAsync(buffer, cancellationToken)
                : ValueTask.FromException<int>(new IOException("Unexpected second upstream read."));

        protected override void Dispose(bool disposing)
        {
            Disposed |= disposing;
            base.Dispose(disposing);
        }
    }

    private sealed class ClosedFlushBodyFeature(PipeWriter writer) : StreamResponseBodyFeature(Stream.Null), IHttpResponseBodyFeature
    {
        PipeWriter IHttpResponseBodyFeature.Writer => writer;
    }

    private sealed class ClosedFlushWriter(bool canceled) : PipeWriter
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();

        public int FlushCount { get; private set; }

        public ReadOnlyMemory<byte> WrittenMemory => _buffer.WrittenMemory;

        public override void Advance(int bytes) => _buffer.Advance(bytes);

        public override Memory<byte> GetMemory(int sizeHint = 0) => _buffer.GetMemory(sizeHint);

        public override Span<byte> GetSpan(int sizeHint = 0) => _buffer.GetSpan(sizeHint);

        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            FlushCount++;
            return ValueTask.FromResult(new FlushResult(isCanceled: canceled, isCompleted: !canceled));
        }

        public override void Complete(Exception? exception = null) { }

        public override void CancelPendingFlush() { }
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
