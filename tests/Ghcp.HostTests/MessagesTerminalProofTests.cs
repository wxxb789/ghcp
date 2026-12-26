using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.Messages;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Ghcp.HostTests;

public sealed class MessagesTerminalProofTests
{
    private const string BasicRequest = """{"model":"claude-opus-5.5","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""";

    private static async Task<HttpResponseMessage> PostMessagesAsync(
        HttpClient client,
        string path,
        string body,
        string contentType = "application/json")
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
    {
        byte[] body = await response.Content.ReadAsByteArrayAsync();
        return JsonDocument.Parse(body);
    }

    [Test, Timeout(10_000)]
    [Arguments("/V1/MESSAGES")]
    [Arguments("/v1/Messages")]
    [Arguments("/v1/messages//")]
    public async Task NonOrdinalMessagesPathsReturnOpenAi404(string path, CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await PostMessagesAsync(app.Client, path, BasicRequest);

        await Assert.That((int)response.StatusCode).IsEqualTo(404).Because(path);
        using JsonDocument body = await ReadJsonAsync(response);
        await Assert.That(body.RootElement.TryGetProperty("type", out _)).IsFalse().Because(path);
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("type").GetString())
            .IsEqualTo("not_found_error").Because(path);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnauthorizedReplayKeepsBodyBytesAndStableHeaders(CancellationToken ct)
    {
        const string replayedBody = """{"id":"msg_replay","type":"message","role":"assistant","model":"claude-opus-5.5","content":[],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":0,"output_tokens":0}}""";
        var captured = new List<(byte[] Body, Dictionary<string, string> Headers)>();
        await using TestApp app = await HostFixture.StartAsync(wrapPrimary: inner =>
        {
            var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return new DelegateHttpHandler(async (message, cancellationToken) =>
            {
                if (message.RequestUri?.AbsolutePath == "/v1/messages")
                {
                    byte[] body = message.Content is null ? [] : await message.Content.ReadAsByteArrayAsync(cancellationToken);
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach ((string name, IEnumerable<string> values) in message.Headers)
                    {
                        headers[name] = string.Join(",", values);
                    }

                    if (message.Content is not null)
                    {
                        foreach ((string name, IEnumerable<string> values) in message.Content.Headers)
                        {
                            headers[name] = string.Join(",", values);
                        }
                    }

                    captured.Add((body, headers));
                    if (captured.Count == 1)
                    {
                        return new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized)
                        {
                            Content = new StringContent(
                                """{"error":{"message":"unauthorized","type":"authentication_error"}}""",
                                Encoding.UTF8,
                                "application/json"),
                        };
                    }

                    return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new StringContent(replayedBody, Encoding.UTF8, "application/json"),
                    };
                }

                return await invoker.SendAsync(message, cancellationToken);
            });
        });

        using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", BasicRequest);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(replayedBody);
        await Assert.That(captured.Count).IsEqualTo(2);
        await Assert.That(captured[0].Body.AsSpan().SequenceEqual(captured[1].Body)).IsTrue();
        await Assert.That(captured[0].Headers["authorization"]).IsNotEqualTo(captured[1].Headers["authorization"]);
        await Assert.That(captured[0].Headers["x-request-id"]).IsNotEqualTo(captured[1].Headers["x-request-id"]);

        string[] firstStable = captured[0].Headers.Keys
            .Where(static key => !key.Equals("authorization", StringComparison.OrdinalIgnoreCase)
                && !key.Equals("x-request-id", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        string[] secondStable = captured[1].Headers.Keys
            .Where(static key => !key.Equals("authorization", StringComparison.OrdinalIgnoreCase)
                && !key.Equals("x-request-id", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        await Assert.That(secondStable.SequenceEqual(firstStable, StringComparer.OrdinalIgnoreCase)).IsTrue()
            .Because(string.Join(",", firstStable) + " vs " + string.Join(",", secondStable));
        foreach (string name in firstStable)
        {
            await Assert.That(captured[1].Headers[name]).IsEqualTo(captured[0].Headers[name]).Because(name);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ClientAbortMidStreamWritesNoErrorFrameAndLogsNoException(CancellationToken ct)
    {
        byte[] s4 = await File.ReadAllBytesAsync(
            Path.Combine(HostFixture.ScenariosDirectory(), "s4", "response.sse"),
            ct);
        byte[] s4Request = await File.ReadAllBytesAsync(
            Path.Combine(HostFixture.ScenariosDirectory(), "s4", "request.json"),
            ct);
        int frameEnd = s4.AsSpan().IndexOf("\n\n"u8) + 2;
        byte[] firstFrame = s4[..frameEnd];
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logProvider = new CapturingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Trace);
            builder.AddProvider(logProvider);
        });

        const string models = """{"data":[{"id":"claude-opus-5.5","supported_endpoints":["/v1/messages"],"capabilities":{"limits":{"max_output_tokens":32000}}}]}""";
        var upstream = new HostCatalogHandler(request => request.RequestUri?.AbsolutePath switch
        {
            "/models" => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(models, Encoding.UTF8, "application/json"),
            },
            "/v1/messages" => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StreamingResponseContent(new BlockingReadStream(firstFrame, blocked)),
            },
            _ => throw new InvalidOperationException("unexpected upstream request"),
        });
        var dispatcher = new UpstreamDispatcher(new HostCatalogFactory(upstream), CopilotHeaders.FallbackEditorVersion);
        var bearer = new StaticMessagesBearer();
        var catalog = new ModelCatalog(dispatcher, bearer);
        await catalog.InitializeAsync(ct);
        var accessor = HostRuntimeFixture.Accessor(bearer, catalog, dispatcher);
        var runner = new GenerativePipelineRunner(
            accessor,
            new ModelResolver(accessor),
            loggerFactory.CreateLogger<GenerativePipelineRunner>());
        var handler = new MessagesHandler(runner);

        using var cancellation = new CancellationTokenSource();
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/v1/messages";
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(s4Request);
        context.RequestAborted = cancellation.Token;
        context.Response.Body = new MemoryStream();

        Task handling = handler.HandleAsync(context);
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, ct);
        await cancellation.CancelAsync();
        await handling.WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, ct);

        byte[] written = ((MemoryStream)context.Response.Body).ToArray();
        await Assert.That(written.AsSpan().SequenceEqual(firstFrame)).IsTrue()
            .Because($"written {written.Length}: {Encoding.UTF8.GetString(written)}");
        await Assert.That(written.AsSpan().IndexOf("event: error"u8) < 0).IsTrue();
        string[] errors = logProvider.Messages
            .Where(static line => line.StartsWith("[Error]", StringComparison.Ordinal)
                || line.StartsWith("[Critical]", StringComparison.Ordinal)
                || line.Contains("Exception", StringComparison.Ordinal))
            .ToArray();
        await Assert.That(errors.Length).IsEqualTo(0).Because(string.Join("\n", errors));
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private sealed class BlockingReadStream(byte[] first, TaskCompletionSource blocked) : Stream
    {
        private bool _firstSent;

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

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_firstSent)
            {
                _firstSent = true;
                first.CopyTo(buffer.Span);
                return first.Length;
            }

            blocked.TrySetResult();
            var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await never.Task.WaitAsync(cancellationToken);
            return 0;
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

    private sealed class StreamingResponseContent(Stream stream) : HttpContent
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

    private sealed class StaticMessagesBearer : IUpstreamBearerSource
    {
        public string? CurrentToken => "static-token";

        public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new UpstreamBearer(
                new Uri("https://copilot.api.test/"),
                "static-token",
                DateTimeOffset.UtcNow.AddHours(1)));

        public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<UpstreamBearer?>(null);
    }
}
