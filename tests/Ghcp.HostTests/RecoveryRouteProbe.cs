using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Kernel.Wire;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

internal static class RecoveryRouteProbe
{
    internal const string ChatPath = "/v1/chat/completions";
    internal const string MessagesPath = "/v1/messages";
    internal const string ResponsesPath = "/v1/responses";
    internal const string Source = "gpt-4.1";
    internal const string Target = "gpt-4.1-mini";
    internal const string MessagesSource = "claude-opus-5.5";
    internal const string MessagesTarget = "claude-sonnet-4.5";
    internal const string TranslatedMessagesSource = "claude-sonnet-5";
    internal const string TranslatedMessagesTarget = "claude-haiku-4.5";
    internal const string TimeoutMessage = "Upstream request timed out before a response was received.";
    internal const string BudgetMessage = "The upstream recovery budget was exhausted.";

    internal const string Catalog = """
        {"data":[
          {"id":"gpt-4.1","supported_endpoints":["/chat/completions","/responses"],"capabilities":{"supports":{"tool_calls":true,"parallel_tool_calls":true,"streaming":true,"vision":true,"reasoning_effort":["low","high"],"adaptive_thinking":true,"structured_outputs":true},"limits":{"max_output_tokens":32000}}},
          {"id":"gpt-4.1-mini","supported_endpoints":["/chat/completions","/responses"],"capabilities":{"supports":{"tool_calls":true,"parallel_tool_calls":true,"streaming":true,"vision":true,"reasoning_effort":["low","high"],"adaptive_thinking":true,"structured_outputs":true},"limits":{"max_output_tokens":8000}}},
          {"id":"claude-opus-5.5","vendor":"Anthropic","supported_endpoints":["/v1/messages"],"capabilities":{"supports":{"tool_calls":true,"parallel_tool_calls":true,"streaming":true,"vision":true,"adaptive_thinking":true,"structured_outputs":true},"limits":{"max_output_tokens":32000}}},
          {"id":"claude-sonnet-4.5","vendor":"Anthropic","supported_endpoints":["/v1/messages"],"capabilities":{"supports":{"tool_calls":true,"streaming":true},"limits":{"max_output_tokens":8000}}},
          {"id":"claude-sonnet-5","vendor":"Anthropic","supported_endpoints":["/chat/completions"],"capabilities":{"supports":{"tool_calls":true,"parallel_tool_calls":true,"streaming":true,"vision":true,"adaptive_thinking":true,"structured_outputs":true},"limits":{"max_output_tokens":32000}}},
          {"id":"claude-haiku-4.5","vendor":"Anthropic","supported_endpoints":["/chat/completions"],"capabilities":{"supports":{"tool_calls":true,"parallel_tool_calls":true,"streaming":true,"vision":true,"adaptive_thinking":true,"structured_outputs":true},"limits":{"max_output_tokens":32000}}},
          {"id":"thin-responses","supported_endpoints":["/responses"],"capabilities":{"supports":{"streaming":false,"structured_outputs":false,"vision":false,"tool_calls":false}}},
          {"id":"chat-only","supported_endpoints":["/chat/completions"],"capabilities":{"supports":{"streaming":false,"structured_outputs":false,"vision":false,"tool_calls":false}}},
          {"id":"image-only","supported_endpoints":["/v1/images/generations"]},
          {"id":"unroutable","supported_endpoints":[],"capabilities":{"supports":{}}}
        ]}
        """;

    internal static ObservingFakeTimeProvider Clock() => new(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero));

    internal static async Task<long> AdvanceZeroRetriesAsync(
        ObservingFakeTimeProvider clock, long checkpoint, CancellationToken ct, int retries = 1)
    {
        long last = checkpoint;
        for (int index = 0; index < retries; index++)
        {
            last = await clock.WaitForNextTimerAsync(TimeSpan.Zero, last).WaitAsync(ct);
            clock.Advance(TimeSpan.Zero);
        }

        return last;
    }

    internal static OverloadFallbackMap Fallback(string source = Source, string target = Target) => new([new(source, target)]);

    internal static string Chat(string model = Source, string extra = "") =>
        $$"""{"model":"{{model}}","messages":[{"role":"user","content":"hello"}]{{extra}}}""";

    internal static string Messages(string model = MessagesSource, string extra = "", int maxTokens = 20_000) =>
        $$"""{"model":"{{model}}","max_tokens":{{maxTokens}},"messages":[{"role":"user","content":"hello"}]{{extra}}}""";

    internal static string Responses(string model = Source, string extra = "") =>
        $$"""{"model":"{{model}}","input":"hello"{{extra}}}""";

    internal static string BodyFor(string route, string extra = "") => route switch
    {
        ChatPath => Chat(extra: extra),
        MessagesPath => Messages(extra: extra),
        ResponsesPath => Responses(extra: extra),
        _ => throw new ArgumentException($"Unknown generative route: {route}", nameof(route)),
    };

    internal static string WirePath(string route) => route switch
    {
        ChatPath => MockEndpointMap.ChatPath,
        MessagesPath => MockEndpointMap.MessagesPath,
        ResponsesPath => MockEndpointMap.ResponsesPath,
        "/v1/responses/resp_bad" => "/responses/resp_bad",
        "/usage" => MockEndpointMap.UsagePath,
        "/models" => MockEndpointMap.ModelsPath,
        _ => throw new ArgumentException($"Unknown generative route: {route}", nameof(route)),
    };

    internal static Exception BodyReadFault(string kind) => kind switch
    {
        "io" => new IOException("simulated body read failure"),
        "aborted" => new SocketException((int)SocketError.OperationAborted),
        "interrupted" => new SocketException((int)SocketError.Interrupted),
        "reset" => new SocketException((int)SocketError.ConnectionReset),
        "disposed" => new ObjectDisposedException("upstream response"),
        _ => throw new ArgumentException($"Unknown body read fault: {kind}", nameof(kind)),
    };

    internal static Func<HttpMessageHandler, HttpMessageHandler> FaultBodyAt(
        string wire,
        string fault,
        TaskCompletionSource<FaultingBodyContent> started,
        Func<bool>? enabled = null) =>
        inner =>
        {
            var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return new DelegateHttpHandler((request, token) =>
            {
                if (request.RequestUri?.AbsolutePath == wire && (enabled?.Invoke() ?? true))
                {
                    var content = new FaultingBodyContent(() => BodyReadFault(fault));
                    started.TrySetResult(content);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
                }

                return invoker.SendAsync(request, token);
            });
        };

    internal static Task<HttpResponseMessage> SendRouteAsync(TestApp app, string route, CancellationToken ct) => route switch
    {
        ChatPath or MessagesPath or ResponsesPath => PostAsync(app, route, ct),
        _ => SendAsync(app, HttpMethod.Get, route, null, ct),
    };

    internal static async Task<HttpResponseMessage> SendAsync(
        TestApp app, HttpMethod method, string path, string? body, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        using var message = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            message.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            string contentType = headers?.GetValueOrDefault("content-type") ?? "application/json";
            message.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }

        if (headers is not null)
        {
            foreach ((string name, string value) in headers)
            {
                if (!string.Equals(name, "content-type", StringComparison.OrdinalIgnoreCase))
                {
                    message.Headers.TryAddWithoutValidation(name, value);
                }
            }
        }

        return await app.Client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    internal static Task<HttpResponseMessage> PostAsync(TestApp app, string path, CancellationToken ct, string? body = null) =>
        SendAsync(app, HttpMethod.Post, path, body ?? BodyFor(path), ct);

    internal static Dictionary<string, string> HeaderMap(JsonElement root) => root.GetProperty("headers")
        .EnumerateObject().ToDictionary(static h => h.Name, static h => h.Value.GetString()!, StringComparer.OrdinalIgnoreCase);

    internal static Dictionary<string, string> Headers(string name, string value) => new(StringComparer.OrdinalIgnoreCase) { [name] = value };

    internal static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.NonValidated.TryGetValues(name, out HeaderStringValues values) ? values.ToString() : null;

    internal static MockScriptStep Capacity(int status = 529, string message = "source busy", string? retryAfter = "0") => new(
        status, retryAfter is null ? null : Headers("retry-after", retryAfter),
        $$$"""{"error":{"message":"{{{message}}}","type":"{{{CapacityType(status)}}}"}}""");

    internal static string CapacityType(int status) => status switch
    {
        429 => "rate_limit_error",
        529 => "overloaded_error",
        _ => "upstream_error",
    };

    internal static string LocalCapacityMessage(int status) => status == 429
        ? "The upstream account is temporarily rate limited."
        : "The selected upstream model is temporarily overloaded.";

    internal static async Task ErrorAsync(
        HttpResponseMessage response, int status, string type, string message, CancellationToken ct,
        bool anthropic = false, string? retryAfter = null)
    {
        string body = await response.Content.ReadAsStringAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(status).Because(body);
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        await Assert.That(root.TryGetProperty("type", out JsonElement outerType) ? outerType.GetString() : null)
            .IsEqualTo(anthropic ? "error" : null);
        JsonElement error = root.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo(message);
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo(type);
        await Assert.That(Header(response, "retry-after")).IsEqualTo(retryAfter);
    }

    internal static async Task<string> FirstFrameAsync(TestApp app, string route, CancellationToken ct)
    {
        string scenario = route switch
        {
            ChatPath => "s2",
            MessagesPath => "s4",
            ResponsesPath => "s7",
            _ => throw new ArgumentException($"Unknown streaming route: {route}", nameof(route)),
        };
        string sse = await File.ReadAllTextAsync(Path.Combine(app.ScenariosDirectory, scenario, "response.sse"), ct);
        return sse[..(sse.IndexOf("\n\n", StringComparison.Ordinal) + 2)];
    }

    internal static async Task<string> ReadFrameAsync(StreamReader reader, CancellationToken ct)
    {
        var frame = new StringBuilder();
        while (await reader.ReadLineAsync(ct) is string line)
        {
            frame.Append(line).Append('\n');
            if (line.Length == 0)
            {
                break;
            }
        }

        return frame.ToString();
    }

    /// <summary>True when a captured chunked HTTP/1.1 response ended with its terminating chunk.</summary>
    internal static bool EndsWithChunkTerminator(MemoryStream received)
    {
        if (received.Length < 5)
        {
            return false;
        }

        Span<byte> tail = stackalloc byte[5];
        long position = received.Position;
        received.Position = received.Length - 5;
        received.ReadExactly(tail);
        received.Position = position;
        return tail.SequenceEqual("0\r\n\r\n"u8);
    }

    internal sealed record Call(string Body, string Hash, string? RequestId);

    internal sealed class Capture : IDisposable
    {
        internal string DirectoryPath { get; } = HostFixture.NewTempDirectory("upstream-route");

        internal List<Call> At(string path)
        {
            var calls = new List<Call>();
            foreach (string file in Directory.GetFiles(DirectoryPath, "*.jsonl"))
            {
                foreach (string line in File.ReadLines(file))
                {
                    using JsonDocument document = JsonDocument.Parse(line);
                    JsonElement root = document.RootElement;
                    if (root.GetProperty(MockCaptureWriter.PathKey).GetString() == path)
                    {
                        calls.Add(new Call(
                            root.GetProperty(MockCaptureWriter.BodyKey).GetString()!,
                            root.GetProperty(MockCaptureWriter.BodySha256Key).GetString()!,
                            root.GetProperty(MockCaptureWriter.RequestIdKey).GetString()));
                    }
                }
            }

            return calls;
        }

        public void Dispose() => Directory.Delete(DirectoryPath, recursive: true);
    }

    internal sealed class AdmissionSignal(Func<AdmissionEvent, bool> matches) : IUpstreamAdmissionObserver
    {
        private readonly TaskCompletionSource<AdmissionEvent> _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task<AdmissionEvent> Event => _signal.Task;

        public void OnEvent(AdmissionEvent admissionEvent)
        {
            if (matches(admissionEvent))
            {
                _signal.TrySetResult(admissionEvent);
            }
        }
    }

    internal sealed class InspectingHandler(HttpMessageHandler inner, Action<HttpRequestMessage> onRequest) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onRequest(request);
            return base.SendAsync(request, cancellationToken);
        }
    }

    internal sealed class FaultingBodyContent(Func<Exception> fault) : HttpContent
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task Started => _started.Task;

        internal async Task WaitForCancellationAsync(CancellationToken cancellationToken)
        {
            _started.TrySetResult();
            using CancellationTokenRegistration registration = cancellationToken.UnsafeRegister(
                static state => ((TaskCompletionSource)state!).TrySetResult(), _canceled);
            await _canceled.Task;
            throw fault();
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            WaitForCancellationAsync(cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
        {
            _started.TrySetResult();
            return Task.FromResult<Stream>(new FaultingStream(this, cancellationToken));
        }

        private sealed class FaultingStream(FaultingBodyContent owner, CancellationToken contentToken) : Stream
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

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await owner.WaitForCancellationAsync(cancellationToken.CanBeCanceled ? cancellationToken : contentToken);
                return 0;
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
