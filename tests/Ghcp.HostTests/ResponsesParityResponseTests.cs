using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Wire;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using static Ghcp.HostTests.ResponsesParitySupport;

namespace Ghcp.HostTests;

public sealed class ResponsesParityResponseTests
{
    private static Task<TestApp> StartAsync(Func<HttpMessageHandler, HttpMessageHandler>? wrapPrimary = null, int maxRetries = 1) =>
        HostFixture.StartAsync(
            wrapPrimary: wrapPrimary,
            timeProvider: new FakeTimeProvider(QueueFixtureClock.Start),
            upstreamQueueMaxRetries: maxRetries,
            jitter: static () => 0.5);

    [Test, Timeout(10_000)]
    public async Task UpstreamStructured400PassesUnchangedWithRetryAfter(CancellationToken ct)
    {
        const string upstreamBody = """{"error":{"message":"bad request","type":"invalid_request_error","extra":true}}""";
        await using TestApp app = await StartAsync(
            wrapPrimary: RespondResponses((_, _) => Task.FromResult(
                JsonResponse(400, upstreamBody, headers: [("retry-after", "5")]))));
        using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", BasicRequest);
        string actual = await response.Content.ReadAsStringAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        await Assert.That(CanonicalEqual(actual, upstreamBody)).IsTrue().Because(actual);
        await Assert.That(response.Headers.RetryAfter?.Delta?.TotalSeconds).IsEqualTo(5);
    }

    [Test, Timeout(10_000)]
    public async Task Upstream404MessageAndCodePasses(CancellationToken ct)
    {
        const string upstreamBody = """{"error":{"message":"","code":"not_found"}}""";
        await using TestApp app = await StartAsync(
            wrapPrimary: RespondResponses((_, _) => Task.FromResult(JsonResponse(404, upstreamBody))));
        using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", BasicRequest);
        string actual = await response.Content.ReadAsStringAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(404);
        await Assert.That(actual).IsEqualTo(upstreamBody);
    }

    [Test, Timeout(10_000)]
    public async Task UpstreamEmptyBodyUsesCreateDefault(CancellationToken ct)
    {
        await using TestApp app = await StartAsync(
            wrapPrimary: RespondResponses((_, _) => Task.FromResult(JsonResponse(500, string.Empty))));
        using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", BasicRequest);
        using JsonDocument parsed = await ReadJsonAsync(response, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(500);
        await Assert.That(parsed.RootElement.GetProperty("error").GetProperty("message").GetString())
            .IsEqualTo("Failed to create responses");
        await Assert.That(parsed.RootElement.GetProperty("error").GetProperty("type").GetString())
            .IsEqualTo("upstream_error");
    }

    [Test, Timeout(10_000)]
    public async Task UpstreamTextBodyIsTrimmedIntoMessage(CancellationToken ct)
    {
        await using TestApp app = await StartAsync(
            wrapPrimary: RespondResponses((_, _) => Task.FromResult(
                JsonResponse(502, "  bad gateway  \n", "text/plain"))));
        using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", BasicRequest);
        using JsonDocument parsed = await ReadJsonAsync(response, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(502);
        await Assert.That(parsed.RootElement.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("bad gateway");
        await Assert.That(parsed.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("upstream_error");
    }

    [Test, Timeout(10_000)]
    public async Task Upstream429And529MapTypesAndCallOnce(CancellationToken ct)
    {
        foreach ((int status, string expectedType) in new[] { (429, "rate_limit_error"), (529, "overloaded_error") })
        {
            int calls = 0;
            await using TestApp app = await StartAsync(
                maxRetries: 0,
                wrapPrimary: RespondResponses(
                    (_, _) => Task.FromResult(JsonResponse(status, "[1,2]")),
                    () => Interlocked.Increment(ref calls)));
            using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", BasicRequest);
            using JsonDocument parsed = await ReadJsonAsync(response, ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(status).Because($"status {status}");
            await Assert.That(parsed.RootElement.GetProperty("error").GetProperty("type").GetString())
                .IsEqualTo(expectedType).Because($"status {status}");
            await Assert.That(calls).IsEqualTo(1).Because($"status {status}");
            await Assert.That(response.Headers.RetryAfter?.Delta?.TotalSeconds).IsEqualTo(1).Because($"status {status}");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TimeoutMapsTo504(CancellationToken ct)
    {
        await using TestApp app = await StartAsync(
            wrapPrimary: RespondResponses((_, _) => Task.FromException<HttpResponseMessage>(new TaskCanceledException("fixture timeout"))));
        using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", BasicRequest);
        using JsonDocument parsed = await ReadJsonAsync(response, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(504);
        await Assert.That(parsed.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("timeout_error");
        await Assert.That(parsed.RootElement.GetProperty("error").GetProperty("message").GetString())
            .IsEqualTo("Upstream request timed out before a response was received.");
    }

    [Test, Timeout(10_000)]
    public async Task ConnectionFailureMapsTo500(CancellationToken ct)
    {
        await using TestApp app = await StartAsync(
            wrapPrimary: RespondResponses((_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("Connection refused (fixture)"))));
        using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", BasicRequest);
        string actual = await response.Content.ReadAsStringAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(500);
        using JsonDocument parsed = JsonDocument.Parse(actual);
        await Assert.That(parsed.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(parsed.RootElement.GetProperty("error").GetProperty("message").GetString()).IsNotEmpty();
    }

    [Test, Timeout(10_000)]
    public async Task UnauthorizedIsReplayedOnce(CancellationToken ct)
    {
        int calls = 0;
        const string okBody = """{"id":"resp_replay","object":"response","status":"completed","output":[]}""";
        await using TestApp app = await StartAsync(
            wrapPrimary: RespondResponses(
                (_, _) =>
                {
                    int call = Interlocked.Increment(ref calls);
                    return Task.FromResult(call == 1
                        ? JsonResponse(401, """{"message":"rejected"}""")
                        : JsonResponse(200, okBody));
                }));
        using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", BasicRequest);
        string actual = await response.Content.ReadAsStringAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(CanonicalEqual(actual, okBody)).IsTrue();
        await Assert.That(calls).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task NonStream201Becomes200WithVerbatimBytes(CancellationToken ct)
    {
        const string upstreamBody = """{ "id" : "resp_1", "status" : "completed", "output" : [] }""";
        await using TestApp app = await StartAsync(
            wrapPrimary: RespondResponses((_, _) => Task.FromResult(JsonResponse(201, upstreamBody))));
        using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", BasicRequest);
        string actual = await response.Content.ReadAsStringAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json");
        await Assert.That(actual).IsEqualTo(upstreamBody);
    }

    [Test, Timeout(10_000)]
    public async Task NonStreamFailedAndErrorBodiesStay200(CancellationToken ct)
    {
        foreach (string body in new[]
        {
            """{"id":"resp_1","status":"failed","output":[]}""",
            """{"id":"resp_1","error":{"message":"boom"},"output":[]}""",
        })
        {
            await using TestApp app = await StartAsync(
                wrapPrimary: RespondResponses((_, _) => Task.FromResult(JsonResponse(200, body))));
            using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", BasicRequest);
            string actual = await response.Content.ReadAsStringAsync(ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(body);
            await Assert.That(actual).IsEqualTo(body).Because(body);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonStreamNonJsonAndSseBodiesReturn500(CancellationToken ct)
    {
        foreach ((string body, string contentType) in new[]
        {
            ("<html>not json</html>", "text/plain"),
            ("event: response.created\ndata: {}\n\n", "text/event-stream"),
            ("", "application/json"),
        })
        {
            await using TestApp app = await StartAsync(
                wrapPrimary: RespondResponses((_, _) => Task.FromResult(JsonResponse(200, body, contentType))));
            using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", BasicRequest);
            string actual = await response.Content.ReadAsStringAsync(ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(500).Because($"{contentType}: {actual}");
            using JsonDocument parsed = JsonDocument.Parse(actual);
            await Assert.That(parsed.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("error");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StreamTrueWithJsonBodyReturns200EmptyWithoutContentType(CancellationToken ct)
    {
        await using TestApp app = await StartAsync(
            wrapPrimary: RespondResponses((_, _) => Task.FromResult(
                JsonResponse(200, """{"id":"resp_1","status":"completed","output":[]}"""))));
        using HttpResponseMessage response = await PostResponsesAsync(
            app.Client,
            "/responses",
            """{"model":"gpt-4.1","input":"hi","stream":true}""");
        byte[] body = await response.Content.ReadAsByteArrayAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(body.Length).IsEqualTo(0);
        await Assert.That(response.Content.Headers.ContentType).IsNull();
    }

    [Test, Timeout(10_000)]
    public async Task StreamFramingEdgesAndIdentityStabilization(CancellationToken ct)
    {
        const string upstream =
            ": ping\nid: 7\nretry: 50\nevent: message\ndata: {\"a\":1}\n\n"
            + "id: 8\nevent: response.output_item.added\ndata: {\"type\":\"response.output_item.added\",\"output_index\":0,\"item\":{\"id\":\"item_A\"}}\n\n"
            + "event: response.output_item.done\ndata: {\"type\":\"response.output_item.done\",\"output_index\":0,\"item\":{\"id\":\"item_B\"}}\n\n"
            + "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"output_index\":0,\"item_id\":\"item_C\",\"delta\":\"x\"}\n\n"
            + "event: response.created\ndata: {\"type\":\"response.created\",\"response\":{\"id\":\"resp_A\"}}\n\n"
            + "event: response.completed\ndata: {\"type\":\"response.completed\",\"response\":{\"id\":\"resp_B\",\"status\":\"completed\"}}\n\n"
            + "data: [DONE]\n\n"
            + "data: tail";
        await using TestApp app = await StartAsync(
            wrapPrimary: RespondResponses((_, _) => Task.FromResult(
                JsonResponse(200, upstream, "text/event-stream"))));
        using HttpResponseMessage response = await PostResponsesAsync(
            app.Client,
            "/responses",
            """{"model":"gpt-4.1","input":"hi","stream":true}""");
        string actual = await response.Content.ReadAsStringAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("text/event-stream");
        await Assert.That(response.Headers.CacheControl?.NoCache).IsTrue();
        string expected =
            "id: 7\nevent: message\ndata: {\"a\":1}\n\n"
            + "id: 8\nevent: response.output_item.added\ndata: {\"type\":\"response.output_item.added\",\"output_index\":0,\"item\":{\"id\":\"item_A\"}}\n\n"
            + "event: response.output_item.done\ndata: {\"type\":\"response.output_item.done\",\"output_index\":0,\"item\":{\"id\":\"item_A\"}}\n\n"
            + "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"output_index\":0,\"item_id\":\"item_A\",\"delta\":\"x\"}\n\n"
            + "event: response.created\ndata: {\"type\":\"response.created\",\"response\":{\"id\":\"resp_A\"}}\n\n"
            + "event: response.completed\ndata: {\"type\":\"response.completed\",\"response\":{\"id\":\"resp_A\",\"status\":\"completed\"}}\n\n"
            + "data: [DONE]\n\n";
        await Assert.That(actual).IsEqualTo(expected);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MidStreamUpstreamFailureEndsWithoutErrorEvent(CancellationToken ct)
    {
        const string firstFrame = "event: response.created\ndata: {\"type\":\"response.created\",\"response\":{\"id\":\"resp_A\"}}\n\n";
        await using TestApp app = await StartAsync(
            wrapPrimary: RespondResponses((_, _) =>
            {
                var content = new ResponsesStreamingContent(new ResponsesFaultingReadStream(Encoding.UTF8.GetBytes(firstFrame)));
                content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            }));
        using HttpResponseMessage response = await PostResponsesAsync(
            app.Client,
            "/responses",
            """{"model":"gpt-4.1","input":"hi","stream":true}""");
        string actual = await response.Content.ReadAsStringAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(actual);
        await Assert.That(actual).IsEqualTo(firstFrame).Because(actual);
        await Assert.That(actual.Contains("event: error", StringComparison.Ordinal)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MidStreamUpstreamFailureOutcomeIsNoneWithStreamFailedEffect(CancellationToken ct)
    {
        const string firstFrame = "event: response.created\ndata: {\"type\":\"response.created\",\"response\":{\"id\":\"resp_A\"}}\n\n";
        int calls = 0;
        await using TestApp app = await StartAsync(
            wrapPrimary: RespondResponses(
                (_, _) =>
                {
                    var content = new ResponsesStreamingContent(new ResponsesFaultingReadStream(Encoding.UTF8.GetBytes(firstFrame)));
                    content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
                },
                () => Interlocked.Increment(ref calls)));
        var runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/v1/responses";
        context.Request.ContentType = "application/json";
        using var requestBody = new MemoryStream(Encoding.UTF8.GetBytes("""{"model":"gpt-4.1","input":"hi","stream":true}"""));
        context.Request.Body = requestBody;
        context.RequestAborted = ct;
        context.Response.Body = new MemoryStream();

        PatchOutcome outcome = await runner.ExecuteAsync(context, ClientProtocol.OpenAiResponses, ct)
            ?? throw new InvalidOperationException("Responses did not produce an outcome.");

        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(outcome.Terminal).IsEqualTo(PatchTerminal.None);
        await Assert.That(outcome.Effects.Contains("stream_upstream_failed")).IsTrue();
        await Assert.That(outcome.Selection.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        string written = Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
        await Assert.That(written).IsEqualTo(firstFrame);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NormalStreamEndOutcomeIsResponseStreamEof(CancellationToken ct)
    {
        const string upstream = "event: response.created\ndata: {\"type\":\"response.created\",\"response\":{\"id\":\"resp_A\"}}\n\n";
        await using TestApp app = await StartAsync(
            wrapPrimary: RespondResponses((_, _) =>
                Task.FromResult(JsonResponse(200, upstream, "text/event-stream"))));
        var runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/v1/responses";
        context.Request.ContentType = "application/json";
        using var requestBody = new MemoryStream(Encoding.UTF8.GetBytes("""{"model":"gpt-4.1","input":"hi","stream":true}"""));
        context.Request.Body = requestBody;
        context.RequestAborted = ct;
        context.Response.Body = new MemoryStream();

        PatchOutcome outcome = await runner.ExecuteAsync(context, ClientProtocol.OpenAiResponses, ct)
            ?? throw new InvalidOperationException("Responses did not produce an outcome.");

        await Assert.That(outcome.Terminal).IsEqualTo(PatchTerminal.ResponseStreamEof);
        await Assert.That(outcome.Effects.Contains("stream_upstream_failed")).IsFalse();
        string written = Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
        await Assert.That(written).IsEqualTo(upstream);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ClientCancellationBeforeFinalEofKeepsTerminalNone(CancellationToken ct)
    {
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var stream = new CancelThenEofStream(abort);
        await using TestApp app = await StartAsync(
            wrapPrimary: RespondResponses((_, _) =>
            {
                var content = new ResponsesStreamingContent(stream);
                content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            }));
        var runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/v1/responses";
        context.Request.ContentType = "application/json";
        using var requestBody = new MemoryStream(Encoding.UTF8.GetBytes("""{"model":"gpt-4.1","input":"hi","stream":true}"""));
        context.Request.Body = requestBody;
        context.RequestAborted = abort.Token;
        context.Response.Body = new MemoryStream();

        PatchOutcome outcome = await runner.ExecuteAsync(context, ClientProtocol.OpenAiResponses, abort.Token)
            ?? throw new InvalidOperationException("Responses did not produce an outcome.");

        await Assert.That(abort.IsCancellationRequested).IsTrue();
        await Assert.That(outcome.Terminal).IsEqualTo(PatchTerminal.None);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DownstreamFlushCompletionAndCancelStopUpstreamRead(CancellationToken ct)
    {
        const string firstFrame = "event: response.created\ndata: {\"type\":\"response.created\",\"response\":{\"id\":\"resp_A\"}}\n\n";
        foreach (bool canceled in new[] { false, true })
        {
            var stream = new FirstFrameThenTrackEofStream(Encoding.UTF8.GetBytes(firstFrame));
            await using TestApp app = await StartAsync(
                wrapPrimary: RespondResponses((_, _) =>
                {
                    var content = new ResponsesStreamingContent(stream);
                    content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
                }));
            var runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
            var context = new DefaultHttpContext();
            context.Request.Method = "POST";
            context.Request.Path = "/v1/responses";
            context.Request.ContentType = "application/json";
            using var requestBody = new MemoryStream(Encoding.UTF8.GetBytes("""{"model":"gpt-4.1","input":"hi","stream":true}"""));
            context.Request.Body = requestBody;
            context.RequestAborted = ct;
            var feature = new FixedFlushResponseBodyFeature(new FixedFlushWriter(canceled));
            context.Features.Set<IHttpResponseBodyFeature>(feature);

            PatchOutcome outcome = await runner.ExecuteAsync(context, ClientProtocol.OpenAiResponses, ct)
                ?? throw new InvalidOperationException("Responses did not produce an outcome.");

            await Assert.That(outcome.Terminal).IsEqualTo(PatchTerminal.None).Because($"canceled={canceled}");
            await Assert.That(stream.SecondReadStarted).IsFalse().Because($"canceled={canceled}");
            await Assert.That(ct.IsCancellationRequested).IsFalse();
        }
    }

    [Test, Timeout(10_000)]
    public async Task MalformedDuplicateKeysAndContentTypeRules(CancellationToken ct)
    {
        await using TestApp app = await StartAsync();
        using HttpResponseMessage malformed = await PostResponsesAsync(app.Client, "/responses", "{bad");
        using JsonDocument malformedBody = await ReadJsonAsync(malformed, ct);
        await Assert.That((int)malformed.StatusCode).IsEqualTo(400);
        await Assert.That(malformedBody.RootElement.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Bad Request");

        using HttpResponseMessage duplicate = await PostResponsesAsync(
            app.Client,
            "/responses",
            """{"model":"gpt-4.1","model":"gpt-4.1","input":"hi"}""");
        await Assert.That((int)duplicate.StatusCode).IsEqualTo(400);

        using HttpResponseMessage missingType = await PostResponsesAsync(app.Client, "/responses", BasicRequest, contentType: null);
        using JsonDocument missingBody = await ReadJsonAsync(missingType, ct);
        await Assert.That((int)missingType.StatusCode).IsEqualTo(400);
        await Assert.That(missingBody.RootElement.GetProperty("error").GetProperty("param").GetString()).IsEqualTo("openai.responses");
        await Assert.That(missingBody.RootElement.GetProperty("error").GetProperty("details")[0].GetProperty("code").GetString())
            .IsEqualTo("invalid_type");

        using HttpResponseMessage wrongType = await PostResponsesAsync(app.Client, "/responses", BasicRequest, "text/plain");
        await Assert.That((int)wrongType.StatusCode).IsEqualTo(400);
        using HttpResponseMessage acceptedType = await PostResponsesAsync(
            app.Client,
            "/responses",
            BasicRequest,
            "application/json; charset=utf-8");
        await Assert.That((int)acceptedType.StatusCode).IsEqualTo(200);
    }

    [Test, Timeout(10_000)]
    public async Task CreateRouteMatrixAndTrailingSlash(CancellationToken ct)
    {
        await using TestApp app = await StartAsync();
        foreach (string path in new[] { "/responses", "/responses/", "/v1/responses", "/v1/responses/" })
        {
            using HttpResponseMessage response = await PostResponsesAsync(app.Client, path, BasicRequest);
            await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(path);
        }

        foreach (string path in new[] { "/V1/Responses", "/v1/responses//", "/api/v1/responses" })
        {
            using HttpResponseMessage response = await PostResponsesAsync(app.Client, path, BasicRequest);
            await Assert.That((int)response.StatusCode).IsEqualTo(404).Because(path);
            using JsonDocument body = await ReadJsonAsync(response, ct);
            await Assert.That(body.RootElement.GetProperty("error").GetProperty("type").GetString())
                .IsEqualTo("not_found_error").Because(path);
        }

        foreach (string path in new[] { "/responses", "/v1/responses" })
        {
            using HttpResponseMessage get = await app.Client.GetAsync(path, ct);
            using HttpResponseMessage put = await app.Client.PutAsync(
                path,
                new StringContent(BasicRequest, Encoding.UTF8, "application/json"),
                ct);
            await Assert.That((int)get.StatusCode).IsEqualTo(404).Because(path);
            await Assert.That((int)put.StatusCode).IsEqualTo(404).Because(path);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private sealed class ResponsesFaultingReadStream(byte[] first) : Stream
    {
        private int _offset;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int remaining = first.Length - _offset;
            if (remaining <= 0)
            {
                return ValueTask.FromException<int>(new IOException("upstream stream failed"));
            }

            int count = Math.Min(remaining, buffer.Length);
            first.AsSpan(_offset, count).CopyTo(buffer.Span);
            _offset += count;
            return ValueTask.FromResult(count);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class CancelThenEofStream(CancellationTokenSource abort) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => 0;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            abort.Cancel();
            return ValueTask.FromResult(0);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FirstFrameThenTrackEofStream(byte[] first) : Stream
    {
        private int _offset;

        public bool SecondReadStarted { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => 0;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_offset >= first.Length)
            {
                SecondReadStarted = true;
                return ValueTask.FromResult(0);
            }

            int length = Math.Min(first.Length - _offset, buffer.Length);
            first.AsSpan(_offset, length).CopyTo(buffer.Span);
            _offset += length;
            return ValueTask.FromResult(length);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FixedFlushWriter(bool canceled) : PipeWriter
    {
        private bool _flushed;

        public override void Advance(int bytes)
        {
        }

        public override Memory<byte> GetMemory(int sizeHint = 0) => new byte[Math.Max(sizeHint, 4096)];

        public override Span<byte> GetSpan(int sizeHint = 0) => new byte[Math.Max(sizeHint, 4096)];

        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            if (!_flushed)
            {
                _flushed = true;
                return ValueTask.FromResult(new FlushResult(isCanceled: canceled, isCompleted: !canceled));
            }

            return ValueTask.FromResult(new FlushResult(isCanceled: false, isCompleted: false));
        }

        public override void Complete(Exception? exception = null)
        {
        }

        public override void CancelPendingFlush()
        {
        }
    }

    private sealed class FixedFlushResponseBodyFeature(PipeWriter writer) : IHttpResponseBodyFeature
    {
        public Stream Stream => Stream.Null;

        public PipeWriter Writer { get; } = writer;

        public void DisableBuffering()
        {
        }

        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SendFileAsync(
            string path,
            long offset,
            long? count,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task CompleteAsync() => Task.CompletedTask;
    }

    private sealed class ResponsesStreamingContent(Stream stream) : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult(stream);

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
            Task.FromResult(stream);

        protected override Task SerializeToStreamAsync(Stream target, System.Net.TransportContext? context) =>
            throw new NotSupportedException();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                stream.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
