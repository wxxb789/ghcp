using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.GenerativePipeline;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

public sealed class MessagesParityTests
{
    private const string BasicRequest = """{"model":"claude-opus-5.5","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""";

    private static async Task<HttpResponseMessage> PostMessagesAsync(
        HttpClient client,
        string path,
        string body,
        string contentType = "application/json",
        (string Name, string Value)[]? headers = null)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        foreach ((string name, string value) in headers ?? [])
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
    {
        byte[] body = await response.Content.ReadAsByteArrayAsync();
        return JsonDocument.Parse(body);
    }

    [Test, Timeout(10_000)]
    public async Task S3NonStreamReturnsExactBytes(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        byte[] request = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s3", "request.json"), ct);
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s3", "response.json"), ct);
        using HttpResponseMessage response = await HostFixture.PostChatAsync(app.Client, "/v1/messages", request);
        byte[] actual = await response.Content.ReadAsByteArrayAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("application/json");
        await Assert.That(actual.SequenceEqual(expected)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task S3TrailingSlashReturnsExactBytes(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        byte[] request = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s3", "request.json"), ct);
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s3", "response.json"), ct);
        using HttpResponseMessage response = await HostFixture.PostChatAsync(app.Client, "/v1/messages/", request);
        byte[] actual = await response.Content.ReadAsByteArrayAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(actual.SequenceEqual(expected)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task S3QueryStringIsServed(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        byte[] request = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s3", "request.json"), ct);
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s3", "response.json"), ct);
        using HttpResponseMessage response = await HostFixture.PostChatAsync(app.Client, "/v1/messages?x=1", request);
        byte[] actual = await response.Content.ReadAsByteArrayAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(actual.SequenceEqual(expected)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task S4StreamReturnsExactSseBytesWithNoCache(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        byte[] request = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s4", "request.json"), ct);
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s4", "response.sse"), ct);
        using HttpResponseMessage response = await HostFixture.PostChatAsync(app.Client, "/v1/messages", request);
        byte[] actual = await response.Content.ReadAsByteArrayAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("text/event-stream");
        await Assert.That(response.Headers.CacheControl?.NoCache).IsTrue();
        await Assert.That(actual.SequenceEqual(expected)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task S4FirstFrameArrivesBeforeUpstreamFinishes(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(holdStream: true);
        byte[] request = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s4", "request.json"), ct);
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s4", "response.sse"), ct);
        using HttpResponseMessage response = await HostFixture.PostChatAsync(app.Client, "/v1/messages", request);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
            byte[] firstFrame = await ReadFirstFrameAsync(stream, ct);
            await Assert.That(firstFrame.Length).IsGreaterThan(0);
            app.Gate.Release();
            using var body = new MemoryStream();
            body.Write(firstFrame);
            await stream.CopyToAsync(body, ct);
            await Assert.That(body.ToArray().SequenceEqual(expected)).IsTrue();
        }
        finally
        {
            app.Gate.Release();
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task S3CapturedUpstreamMatchesScenario(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-messages-s3");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            byte[] request = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s3", "request.json"), ct);
            using HttpResponseMessage response = await HostFixture.PostChatAsync(app.Client, "/v1/messages", request);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            List<MessagesCaptureEntry> entries = ReadCapture(capture);
            MessagesCaptureEntry call = entries.Single(entry => entry.Path == MockEndpointMap.MessagesPath);
            string expected = await File.ReadAllTextAsync(Path.Combine(app.ScenariosDirectory, "s3", "upstream.messages.json"), ct);
            await Assert.That(FixtureCanonicalEqual(call.Body, expected)).IsTrue().Because(call.Body);
            await Assert.That(call.HeaderValues["x-initiator"]).IsEqualTo("agent");
            await Assert.That(call.Headers.Contains("anthropic-version")).IsFalse();
            await Assert.That(call.Headers.Contains("copilot-vision-request")).IsFalse();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task S4CapturedUpstreamMatchesScenario(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-messages-s4");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            byte[] request = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s4", "request.json"), ct);
            using HttpResponseMessage response = await HostFixture.PostChatAsync(app.Client, "/v1/messages", request);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            await response.Content.ReadAsByteArrayAsync(ct);
            MessagesCaptureEntry call = ReadCapture(capture).Single(entry => entry.Path == MockEndpointMap.MessagesPath);
            string expected = await File.ReadAllTextAsync(Path.Combine(app.ScenariosDirectory, "s4", "upstream.messages.json"), ct);
            await Assert.That(FixtureCanonicalEqual(call.Body, expected)).IsTrue().Because(call.Body);
            await Assert.That(call.HeaderValues["x-initiator"]).IsEqualTo("agent");
            await Assert.That(call.Headers.Contains("anthropic-version")).IsFalse();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MessagesForwardsClientHeadersAndStripsAnthropicOnlyOnes(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-messages-headers");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            using HttpResponseMessage response = await PostMessagesAsync(
                app.Client,
                "/v1/messages",
                BasicRequest,
                headers:
                [
                    ("anthropic-version", "2023-06-01"),
                    ("x-api-key", "client-secret-key"),
                    ("anthropic-beta", "context-1m-2025-08-07, keep-me, mid-conversation-system-2025-01-01, another-beta, ,"),
                    ("x-interaction-id", "client-interaction"),
                    ("x-client-machine-id", "machine-1"),
                    ("x-interaction-type", "conversation-user"),
                ]);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            MessagesCaptureEntry call = ReadCapture(capture).Single(entry => entry.Path == MockEndpointMap.MessagesPath);
            await Assert.That(call.HeaderValues["x-initiator"]).IsEqualTo("agent");
            await Assert.That(call.HeaderValues["x-interaction-type"]).IsEqualTo("conversation-user");
            await Assert.That(call.HeaderValues["anthropic-beta"]).IsEqualTo("keep-me,another-beta");
            await Assert.That(call.Headers.Contains("x-interaction-id")).IsTrue();
            await Assert.That(call.Headers.Contains("x-client-machine-id")).IsTrue();
            await Assert.That(call.Headers.Contains("anthropic-version")).IsFalse();
            await Assert.That(call.Headers.Contains("x-api-key")).IsFalse();
            await Assert.That(call.Headers.Contains("copilot-vision-request")).IsFalse();
            await Assert.That(call.Headers.Contains("x-github-api-version")).IsTrue();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MessagesWithoutClientInteractionHeadersHasNoDefaults(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-messages-no-defaults");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", BasicRequest);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            MessagesCaptureEntry call = ReadCapture(capture).Single(entry => entry.Path == MockEndpointMap.MessagesPath);
            await Assert.That(call.HeaderValues["x-initiator"]).IsEqualTo("agent");
            await Assert.That(call.Headers.Contains("x-interaction-type")).IsFalse();
            await Assert.That(call.Headers.Contains("x-interaction-id")).IsFalse();
            await Assert.That(call.Headers.Contains("copilot-vision-request")).IsFalse();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task VisionBlockNeverSendsCopilotVisionHeader(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-messages-vision");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            const string body = """{"model":"claude-opus-5.5","max_tokens":64,"messages":[{"role":"user","content":[{"type":"text","text":"hi"},{"type":"image","source":{"type":"base64","media_type":"image/png","data":"aGVsbG8="}}]}]}""";
            using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", body);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            MessagesCaptureEntry call = ReadCapture(capture).Single(entry => entry.Path == MockEndpointMap.MessagesPath);
            await Assert.That(call.Headers.Contains("copilot-vision-request")).IsFalse();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DatedOpusIdResolvesToNativeCatalogModel(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-messages-dated-opus");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            const string body = """{"model":"claude-opus-4-1-20250805","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""";
            using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", body);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            MessagesCaptureEntry call = ReadCapture(capture).Single(entry => entry.Path == MockEndpointMap.MessagesPath);
            using JsonDocument parsed = JsonDocument.Parse(call.Body);
            await Assert.That(parsed.RootElement.GetProperty("model").GetString()).IsEqualTo("claude-opus-5.5");
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DatedHaikuIdResolvesToNativeAndRemovesOutputConfig(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-messages-dated-haiku");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            const string body = """{"model":"claude-haiku-4-5-20251001","max_tokens":64,"output_config":{"effort":"high"},"messages":[{"role":"user","content":"hi"}]}""";
            using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", body);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            MessagesCaptureEntry call = ReadCapture(capture).Single(entry => entry.Path == MockEndpointMap.MessagesPath);
            using JsonDocument parsed = JsonDocument.Parse(call.Body);
            await Assert.That(parsed.RootElement.GetProperty("model").GetString()).IsEqualTo("claude-haiku-4.5");
            await Assert.That(parsed.RootElement.TryGetProperty("output_config", out _)).IsFalse();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DatedSonnetIdResolvesToChatOnlyPending400(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-messages-dated-sonnet");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            const string body = """{"model":"claude-sonnet-4-5-20250929","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""";
            using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", body);
            await Assert.That((int)response.StatusCode).IsEqualTo(400);
            using JsonDocument error = await ReadJsonAsync(response);
            await Assert.That(error.RootElement.GetProperty("type").GetString()).IsEqualTo("error");
            await Assert.That(error.RootElement.GetProperty("error").GetProperty("param").GetString()).IsEqualTo("model");
            await Assert.That(error.RootElement.GetProperty("error").GetProperty("message").GetString())
                .IsEqualTo(PassthroughDecision.NonNativePendingMessage);
            await Assert.That(ReadCapture(capture).Any(entry => entry.Path == MockEndpointMap.MessagesPath)).IsFalse();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownAndChatOnlyModelsReturnPending400(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage unknown = await PostMessagesAsync(
            app.Client,
            "/v1/messages",
            """{"model":"claude-x","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""");
        using HttpResponseMessage chatOnly = await PostMessagesAsync(
            app.Client,
            "/v1/messages",
            """{"model":"claude-sonnet-5","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""");
        await Assert.That((int)unknown.StatusCode).IsEqualTo(400);
        await Assert.That((int)chatOnly.StatusCode).IsEqualTo(400);
        using JsonDocument unknownBody = await ReadJsonAsync(unknown);
        using JsonDocument chatBody = await ReadJsonAsync(chatOnly);
        await Assert.That(unknownBody.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        await Assert.That(unknownBody.RootElement.GetProperty("error").GetProperty("param").GetString()).IsEqualTo("model");
        await Assert.That(chatBody.RootElement.GetProperty("error").GetProperty("message").GetString())
            .IsEqualTo(PassthroughDecision.NonNativePendingMessage);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task Sonnet45FormatIsRejectedWithFormat400(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        const string body = """{"model":"claude-sonnet-4.5","max_tokens":64,"output_config":{"format":{"type":"json_schema","schema":{},"name":"n"}},"messages":[{"role":"user","content":"hi"}]}""";
        using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", body);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        using JsonDocument error = await ReadJsonAsync(response);
        JsonElement inner = error.RootElement.GetProperty("error");
        await Assert.That(inner.GetProperty("param").GetString()).IsEqualTo("output_config.format");
        await Assert.That(inner.GetProperty("code").GetString()).IsEqualTo("unsupported_output_config_format");
        await Assert.That(inner.GetProperty("message").GetString()).IsEqualTo(PassthroughDecision.FormatNotSupportedMessage);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OpusStructuredFormatStaysNative(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-messages-format");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            const string body = """{"model":"claude-opus-5.5","max_tokens":64,"output_config":{"format":{"type":"json_schema","schema":{"type":"object"},"name":"shape"}},"messages":[{"role":"user","content":"hi"}]}""";
            using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", body);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            MessagesCaptureEntry call = ReadCapture(capture).Single(entry => entry.Path == MockEndpointMap.MessagesPath);
            using JsonDocument parsed = JsonDocument.Parse(call.Body);
            JsonElement format = parsed.RootElement.GetProperty("output_config").GetProperty("format");
            await Assert.That(format.GetProperty("type").GetString()).IsEqualTo("json_schema");
            await Assert.That(format.TryGetProperty("name", out _)).IsFalse();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LegacyOutputFormatIsUpgradedBeforeDispatch(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-messages-legacy");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            const string body = """{"model":"claude-opus-5.5","max_tokens":64,"output_format":{"type":"json_schema","schema":{"type":"object"}},"messages":[{"role":"user","content":"hi"}]}""";
            using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", body);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            MessagesCaptureEntry call = ReadCapture(capture).Single(entry => entry.Path == MockEndpointMap.MessagesPath);
            using JsonDocument parsed = JsonDocument.Parse(call.Body);
            await Assert.That(parsed.RootElement.TryGetProperty("output_format", out _)).IsFalse();
            await Assert.That(parsed.RootElement.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString())
                .IsEqualTo("json_schema");
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerInBodyStripsAndSetsSubagentHeaders(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-messages-marker");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            const string body = """{"model":"claude-opus-5.5","max_tokens":64,"messages":[{"role":"user","content":"before __SUBAGENT_MARKER__{\"agent_id\":\"agent-9\",\"session_id\":\"sess-9\"} after"}]}""";
            using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", body);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            MessagesCaptureEntry call = ReadCapture(capture).Single(entry => entry.Path == MockEndpointMap.MessagesPath);
            await Assert.That(call.HeaderValues["x-interaction-type"]).IsEqualTo("conversation-subagent");
            await Assert.That(call.Headers.Contains("x-agent-task-id")).IsTrue();
            await Assert.That(call.Headers.Contains("x-client-session-id")).IsTrue();
            await Assert.That(call.Body.Contains("__SUBAGENT_MARKER__", StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ImageOnlyModelRejectedAfterResolution(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-messages-image");
        try
        {
            const string models = """{"data":[{"id":"image-only","vendor":"test","name":"Image Only","supported_endpoints":["/v1/images/generations"]}]}""";
            await using TestApp app = await HostFixture.StartAsync(modelsBody: models, captureDirectory: capture);
            const string body = """{"model":"image-only","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""";
            using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", body);
            await Assert.That((int)response.StatusCode).IsEqualTo(400);
            using JsonDocument error = await ReadJsonAsync(response);
            await Assert.That(error.RootElement.GetProperty("type").GetString()).IsEqualTo("error");
            await Assert.That(error.RootElement.GetProperty("error").GetProperty("param").GetString()).IsEqualTo("model");
            await Assert.That(error.RootElement.GetProperty("error").GetProperty("message").GetString())
                .IsEqualTo("This model only supports Images. Use /v1/images/generations or /v1/images/edits.");
            await Assert.That(ReadCapture(capture).Any(entry => entry.Path == MockEndpointMap.MessagesPath)).IsFalse();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InvalidJsonReturns400AnthropicDialect(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", "{bad");
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        using JsonDocument error = await ReadJsonAsync(response);
        await Assert.That(error.RootElement.GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(error.RootElement.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Bad Request");
        await Assert.That(error.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MissingMaxTokensReturnsValidationDetailsInAnthropicDialect(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        const string body = """{"model":"claude-opus-5.5","messages":[{"role":"user","content":"hi"}]}""";
        using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", body);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        using JsonDocument error = await ReadJsonAsync(response);
        JsonElement inner = error.RootElement.GetProperty("error");
        await Assert.That(inner.GetProperty("message").GetString()).IsEqualTo("Invalid request payload");
        await Assert.That(inner.GetProperty("param").GetString()).IsEqualTo("anthropic.messages");
        JsonElement detail = inner.GetProperty("details")[0];
        await Assert.That(detail.GetProperty("path")[0].GetString()).IsEqualTo("max_tokens");
        await Assert.That(detail.GetProperty("code").GetString()).IsEqualTo("invalid_type");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task WrongContentTypeReturns400AnthropicDialect(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", BasicRequest, "text/plain");
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        using JsonDocument error = await ReadJsonAsync(response);
        await Assert.That(error.RootElement.GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(error.RootElement.GetProperty("error").GetProperty("details")[0].GetProperty("code").GetString())
            .IsEqualTo("invalid_type");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DuplicateKeysReturn400AnthropicDialect(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        const string body = """{"model":"claude-opus-5.5","model":"claude-opus-5.5","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""";
        using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", body);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        using JsonDocument error = await ReadJsonAsync(response);
        await Assert.That(error.RootElement.GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(error.RootElement.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Bad Request");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GetAndPutMessagesReturn404AnthropicDialect(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage get = await app.Client.GetAsync("/v1/messages", ct);
        using HttpResponseMessage put = await app.Client.PutAsync("/v1/messages", new StringContent(BasicRequest, Encoding.UTF8, "application/json"), ct);
        await Assert.That((int)get.StatusCode).IsEqualTo(404);
        await Assert.That((int)put.StatusCode).IsEqualTo(404);
        using JsonDocument getBody = await ReadJsonAsync(get);
        using JsonDocument putBody = await ReadJsonAsync(put);
        await Assert.That(getBody.RootElement.GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(getBody.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("not_found_error");
        await Assert.That(getBody.RootElement.GetProperty("error").GetProperty("message").GetString())
            .IsEqualTo("Unknown endpoint. Check the request path.");
        await Assert.That(putBody.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("not_found_error");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MidStreamUpstreamFailureEndsWithoutErrorEvent(CancellationToken ct)
    {
        const string firstFrame = "event: a\ndata: {\"x\":1}\n\n";
        await using TestApp app = await HostFixture.StartAsync(wrapPrimary: inner =>
        {
            var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return new DelegateHttpHandler(async (message, cancellationToken) =>
            {
                if (message.RequestUri?.AbsolutePath == "/v1/messages")
                {
                    var content = new StreamingContent(new FaultingReadStream(Encoding.UTF8.GetBytes(firstFrame)));
                    content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
                    return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content };
                }

                return await invoker.SendAsync(message, cancellationToken);
            });
        });

        const string streamRequest = """{"model":"claude-opus-5.5","max_tokens":64,"stream":true,"messages":[{"role":"user","content":"hi"}]}""";
        using HttpResponseMessage response = await PostMessagesAsync(app.Client, "/v1/messages", streamRequest);
        byte[] body = await response.Content.ReadAsByteArrayAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200)
            .Because($"{response.StatusCode} {Encoding.UTF8.GetString(body)}");
        await Assert.That(body.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(firstFrame))).IsTrue()
            .Because(Encoding.UTF8.GetString(body));
        await Assert.That(Encoding.UTF8.GetString(body).Contains("event: error", StringComparison.Ordinal)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static async Task<byte[]> ReadFirstFrameAsync(Stream stream, CancellationToken ct)
    {
        using var collected = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            int read = await stream.ReadAsync(buffer, 0, buffer.Length, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
            if (read == 0)
            {
                throw new InvalidOperationException("upstream closed before first frame");
            }

            collected.Write(buffer, 0, read);
            byte[] bytes = collected.ToArray();
            for (int index = 0; index + 1 < bytes.Length; index++)
            {
                if (bytes[index] == (byte)'\n' && bytes[index + 1] == (byte)'\n')
                {
                    return bytes[..(index + 2)];
                }
            }
        }
    }

    private sealed class FaultingReadStream(byte[] first) : Stream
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

    private sealed class StreamingContent(Stream stream) : HttpContent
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

    private sealed record MessagesCaptureEntry(string Path, string Body, HashSet<string> Headers, Dictionary<string, string> HeaderValues);

    private static List<MessagesCaptureEntry> ReadCapture(string captureDirectory)
    {
        var entries = new List<MessagesCaptureEntry>();
        foreach (string file in Directory.GetFiles(captureDirectory, "*.jsonl"))
        {
            foreach (string line in File.ReadAllLines(file))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                using JsonDocument document = JsonDocument.Parse(line);
                JsonElement root = document.RootElement;
                var headers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (JsonElement header in root.GetProperty(MockCaptureWriter.HeadersKey).EnumerateArray())
                {
                    headers.Add(header.GetString()!);
                }

                var headerValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (root.TryGetProperty(MockCaptureWriter.HeaderValuesKey, out JsonElement values))
                {
                    foreach (JsonProperty property in values.EnumerateObject())
                    {
                        headerValues[property.Name] = property.Value.GetString()!;
                    }
                }

                entries.Add(new MessagesCaptureEntry(
                    root.GetProperty(MockCaptureWriter.PathKey).GetString()!,
                    root.GetProperty(MockCaptureWriter.BodyKey).GetString()!,
                    headers,
                    headerValues));
            }
        }

        return entries;
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static bool FixtureCanonicalEqual(string leftJson, string rightJson)
    {
        using JsonDocument left = JsonDocument.Parse(leftJson);
        using JsonDocument right = JsonDocument.Parse(rightJson);
        return CanonicalEqual(left.RootElement, right.RootElement);
    }

    private static bool CanonicalEqual(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != right.ValueKind)
        {
            return false;
        }

        if (left.ValueKind == JsonValueKind.Object)
        {
            Dictionary<string, JsonElement> leftProperties = left.EnumerateObject().ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
            Dictionary<string, JsonElement> rightProperties = right.EnumerateObject().ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
            return leftProperties.Count == rightProperties.Count
                && leftProperties.All(pair => rightProperties.TryGetValue(pair.Key, out JsonElement other) && CanonicalEqual(pair.Value, other));
        }

        if (left.ValueKind == JsonValueKind.Array)
        {
            return left.GetArrayLength() == right.GetArrayLength()
                && left.EnumerateArray().Zip(right.EnumerateArray()).All(pair => CanonicalEqual(pair.First, pair.Second));
        }

        if (left.ValueKind == JsonValueKind.Number)
        {
            return left.TryGetDouble(out double leftNumber) && right.TryGetDouble(out double rightNumber)
                && (leftNumber == rightNumber || leftNumber.Equals(rightNumber));
        }

        if (left.ValueKind == JsonValueKind.String)
        {
            return left.GetString() == right.GetString();
        }

        return true;
    }
}
