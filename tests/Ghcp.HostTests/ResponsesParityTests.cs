using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.WireSelection;
using Ghcp.Hosting;
using Ghcp.Kernel.Wire;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static Ghcp.HostTests.ResponsesParitySupport;

namespace Ghcp.HostTests;

public sealed class ResponsesParityTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [Timeout(10_000)]
    public async Task LargeUnchangedBodyReachesLoopbackUpstreamOverHttp11(bool withBom, CancellationToken ct)
    {
        var received = new TaskCompletionSource<(string Protocol, byte[] Body)>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using WebApplication upstream = MockUpstreamApplication.Create(new MockUpstreamOptions
        {
            Port = 0,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
        }, configureBuilder: null);
        upstream.Use(async (context, next) =>
        {
            if (context.Request.Path != MockEndpointMap.ResponsesPath)
            {
                await next(context);
                return;
            }

            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body, context.RequestAborted);
            received.SetResult((context.Request.Protocol, body.ToArray()));
            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(MockEndpointMap.ResponsesNonStreamBody, context.RequestAborted);
        });
        await upstream.StartAsync(ct);

        await using WebApplication app = await GhcpApplication.CreateAsync(new GhcpRuntimeOptions
        {
            GitHubToken = MockCredentials.GitHubToken,
            GitHubApiBaseUrl = new Uri(upstream.Urls.Single()),
            ConfigureSocketsHandler = handler => OutboundGuard.Configure(handler, static socket => new PinningNetworkStream(socket)),
        }, builder => builder.WebHost.UseTestServer(), ct);
        await app.StartAsync(ct);
        using HttpClient client = app.GetTestClient();

        // Already shaped; the large body exceeds the client's small-write buffer.
        byte[] expected = Encoding.UTF8.GetBytes($$"""{"model": "gpt-4.1", "store": false, "input": "{{new string('x', 256 * 1024)}}"}""");
        byte[] requestBody = withBom ? [0xEF, 0xBB, 0xBF, .. expected] : expected;
        using var content = new ByteArrayContent(requestBody);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using HttpResponseMessage response = await client.PostAsync("/v1/responses", content, ct);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        (string protocol, byte[] capturedBody) = await received.Task.WaitAsync(ct);
        await Assert.That(protocol).IsEqualTo("HTTP/1.1");
        await Assert.That(capturedBody.AsSpan().SequenceEqual(expected)).IsTrue();
    }

    private sealed class PinningNetworkStream(Socket socket) : NetworkStream(socket, ownsSocket: true)
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            // Loopback can complete synchronously; enforce the same pinning requirement as a pending send.
            using MemoryHandle pin = buffer.Pin();
            await base.WriteAsync(buffer, cancellationToken);
        }
    }

    [Test, Timeout(10_000)]
    public async Task S7StreamMatchesOracleAndUpstreamCapture(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-responses-s7");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            byte[] request = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s7", "request.json"), ct);
            using HttpResponseMessage response = await PostResponsesAsync(
                app.Client,
                "/v1/responses",
                Encoding.UTF8.GetString(request));
            string actual = await response.Content.ReadAsStringAsync(ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(actual);
            await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("text/event-stream");
            await Assert.That(response.Headers.CacheControl?.NoCache).IsTrue();
            string expected = await File.ReadAllTextAsync(
                Path.Combine(app.ScenariosDirectory, "s7", "response.client.sse"),
                ct);
            await AssertSseEventsEqualAsync(actual, expected, ct);

            ResponsesCaptureEntry call = await LastResponsesCaptureAsync(capture, ct);
            string expectedUpstream = await File.ReadAllTextAsync(
                Path.Combine(app.ScenariosDirectory, "s7", "upstream.responses.json"),
                ct);
            await Assert.That(CanonicalEqual(call.Body, expectedUpstream)).IsTrue().Because(call.Body);
            await Assert.That(call.HeaderValues["x-initiator"]).IsEqualTo("agent");
            await Assert.That(call.HeaderValues["x-interaction-type"]).IsEqualTo("conversation-subagent");
            await Assert.That(call.HeaderValues["x-agent-task-id"]).IsEqualTo("bench-agent");
            await Assert.That(call.HeaderValues["x-client-session-id"]).IsEqualTo("bench-session");
            await Assert.That(call.Headers.Contains("openai-beta")).IsFalse();
            await Assert.That(call.Headers.Contains("x-github-api-version")).IsTrue();
            await Assert.That(call.Body.Contains("__SUBAGENT_MARKER__", StringComparison.Ordinal)).IsFalse();
            await Assert.That(call.Body.Contains("item_reference", StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task S7RunnerOutcomeReportsPassthroughPatchedTier(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        byte[] request = await File.ReadAllBytesAsync(
            Path.Combine(app.ScenariosDirectory, "s7", "request.json"),
            ct);
        var runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/v1/responses";
        context.Request.ContentType = "application/json";
        using var requestBody = new MemoryStream(request);
        context.Request.Body = requestBody;
        context.RequestAborted = ct;
        context.Response.Body = new MemoryStream();

        PatchOutcome outcome = await runner.ExecuteAsync(context, ClientProtocol.OpenAiResponses, ct)
            ?? throw new InvalidOperationException("Responses did not produce an outcome.");

        await Assert.That(outcome.Selection.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(outcome.Selection.Decision.Wire).IsEqualTo(UpstreamWire.CopilotResponses);
        await Assert.That(outcome.Selection.Decision.ClientProtocol).IsEqualTo(ClientProtocol.OpenAiResponses);
        await Assert.That(outcome.Terminal).IsEqualTo(PatchTerminal.None);
        await Assert.That(context.Response.StatusCode).IsEqualTo(200);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SseComparisonRejectsMissingTrailingBlankLine(CancellationToken ct)
    {
        const string complete = "event: response.created\ndata: {\"a\":1}\n\n";
        const string missingBlankLine = "event: response.created\ndata: {\"a\":1}\n";
        const string unterminatedTail = complete + "data: tail";
        const string pendingFrame = complete + "data: extra\n";
        const string pendingEvent = complete + "event: response.completed\n";

        await Assert.That(SseEventsEqual(complete, complete)).IsTrue();
        await Assert.That(SseEventsEqual(complete, missingBlankLine)).IsFalse();
        await Assert.That(SseEventsEqual(missingBlankLine, complete)).IsFalse();
        await Assert.That(SseEventsEqual(unterminatedTail, complete)).IsFalse();
        await Assert.That(ParseSse(unterminatedTail).Complete).IsFalse();
        await Assert.That(ParseSse(pendingFrame).Complete).IsFalse();
        await Assert.That(ParseSse(pendingEvent).Complete).IsFalse();
        await Assert.That(SseEventsEqual(pendingFrame, complete)).IsFalse();
        await Assert.That(SseEventsEqual(pendingEvent, complete)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task S7FirstFrameArrivesBeforeUpstreamFinishes(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(holdStream: true);
        byte[] request = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s7", "request.json"), ct);
        using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", Encoding.UTF8.GetString(request));
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
            var collected = new MemoryStream();
            var buffer = new byte[4096];
            int read = await stream.ReadAsync(buffer, 0, buffer.Length, ct)
                .WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, ct);
            await Assert.That(read).IsGreaterThan(0);
            collected.Write(buffer, 0, read);
            app.Gate.Release();
            await stream.CopyToAsync(collected, ct);
            string actual = Encoding.UTF8.GetString(collected.ToArray());
            string expected = await File.ReadAllTextAsync(
                Path.Combine(app.ScenariosDirectory, "s7", "response.client.sse"),
                ct);
            await AssertSseEventsEqualAsync(actual, expected, ct);
        }
        finally
        {
            app.Gate.Release();
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MockResponsesRoutesServeAndCapture(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-responses-mock-routes");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            using HttpResponseMessage nonStream = await PostResponsesAsync(
                app.Client,
                "/responses",
                """{"model":"gpt-4.1","input":"hi","stream":false}""");
            byte[] actualBody = await nonStream.Content.ReadAsByteArrayAsync(ct);
            await Assert.That((int)nonStream.StatusCode).IsEqualTo(200);
            await Assert.That(actualBody.SequenceEqual(MockEndpointMap.ResponsesNonStreamBody)).IsTrue();

            using HttpResponseMessage inputTokens = await PostResponsesAsync(
                app.Client,
                "/responses/input_tokens",
                """{"input":"hi"}""");
            await Assert.That((int)inputTokens.StatusCode).IsEqualTo(200);
            await Assert.That((await inputTokens.Content.ReadAsByteArrayAsync(ct)).SequenceEqual(MockEndpointMap.ResponsesInputTokensBody)).IsTrue();

            using HttpResponseMessage retrieve = await app.Client.GetAsync("/responses/resp_x", ct);
            await Assert.That((int)retrieve.StatusCode).IsEqualTo(200);
            using HttpResponseMessage items = await app.Client.GetAsync("/responses/resp_x/input_items", ct);
            await Assert.That((int)items.StatusCode).IsEqualTo(200);
            using HttpResponseMessage delete = await app.Client.DeleteAsync("/responses/resp_x", ct);
            await Assert.That((int)delete.StatusCode).IsEqualTo(200);

            await Assert.That(app.Control.GetPathCount(MockEndpointMap.ResponsesPath)).IsEqualTo(1);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.ResponsesInputTokensPath)).IsEqualTo(1);
            await Assert.That(app.Control.GetPathCount("/responses/resp_x")).IsGreaterThanOrEqualTo(2);
            await Assert.That(app.Control.GetPathCount("/responses/resp_x/input_items")).IsEqualTo(1);

            List<ResponsesCaptureEntry> entries = ReadCapture(capture);
            ResponsesCaptureEntry inputTokensEntry = entries.Single(e => e.Path == MockEndpointMap.ResponsesInputTokensPath);
            using JsonDocument tokenBody = JsonDocument.Parse(inputTokensEntry.Body);
            await Assert.That(tokenBody.RootElement.GetProperty("store").GetBoolean()).IsFalse();
            await Assert.That(entries.Where(e => e.Path.StartsWith("/responses/resp_x", StringComparison.Ordinal)).All(e => e.Body.Length == 0)).IsTrue();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InitiatorResolutionTable(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-responses-initiator");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            (string Body, string Expected)[] cases =
            [
                ("""{"model":"gpt-4.1","input":"hi"}""", "user"),
                ("""{"model":"gpt-4.1","input":[{"type":"message","role":"assistant","content":"hi"}]}""", "agent"),
                ("""{"model":"gpt-4.1","input":[{"type":"function_call","call_id":"c","name":"f","arguments":"{}"},{"type":"function_call_output","call_id":"c","output":"x"}]}""", "agent"),
                ("""{"model":"gpt-4.1","input":[{"type":"function_call_output","call_id":"orphan","output":"x"}]}""", "user"),
                ("""{"model":"gpt-4.1","input":[]}""", "user"),
                ("""{"model":"gpt-4.1","input":null}""", "user"),
                ("""{"model":"gpt-4.1","input":[{"type":"message","role":"system","content":"hi"}]}""", "user"),
            ];
            int expectedCount = 0;
            foreach ((string body, string expected) in cases)
            {
                using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", body);
                await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(body);
                expectedCount++;
                List<ResponsesCaptureEntry> snapshot = ReadCapture(capture)
                    .Where(entry => entry.Path == MockEndpointMap.ResponsesPath)
                    .ToList();
                await Assert.That(snapshot.Count).IsEqualTo(expectedCount);
                await Assert.That(snapshot[^1].HeaderValues["x-initiator"]).IsEqualTo(expected).Because(body);
            }
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task HeaderOverridesContextHeadersAndForbiddenHeaders(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-responses-headers");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            var headers = new (string, string)[]
            {
                ("x-interaction-type", "conversation-agent"),
                ("x-interaction-id", "interaction-1"),
                ("x-session-id", "session-alias"),
                ("x-client-machine-id", "machine-1"),
                ("x-client-agent-id", "agent-1"),
                ("x-client-request-id", "request-1"),
                ("openai-beta", "responses=v1"),
                ("openai-organization", "org-secret"),
                ("x-initiator", "bogus"),
            };
            using HttpResponseMessage response = await PostResponsesAsync(
                app.Client,
                "/responses",
                BasicRequest,
                headers: headers);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            ResponsesCaptureEntry call = await LastResponsesCaptureAsync(capture, ct);
            await Assert.That(call.HeaderValues["x-initiator"]).IsEqualTo("agent");
            await Assert.That(call.HeaderValues["x-interaction-type"]).IsEqualTo("conversation-agent");
            await Assert.That(call.HeaderValues["x-interaction-id"]).IsEqualTo("interaction-1");
            await Assert.That(call.HeaderValues["x-client-session-id"]).IsEqualTo("session-alias");
            await Assert.That(call.Headers.Contains("x-session-id")).IsFalse();
            await Assert.That(call.Headers.Contains("x-client-machine-id")).IsTrue();
            await Assert.That(call.Headers.Contains("openai-beta")).IsFalse();
            await Assert.That(call.Headers.Contains("openai-organization")).IsFalse();
            await Assert.That(call.HeaderValues["x-github-api-version"]).IsEqualTo("2025-04-01");
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NoDefaultInteractionHeadersAndConversationUserOverride(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-responses-no-defaults");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", BasicRequest);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            ResponsesCaptureEntry call = await LastResponsesCaptureAsync(capture, ct);
            await Assert.That(call.Headers.Contains("x-interaction-type")).IsFalse();
            await Assert.That(call.Headers.Contains("x-interaction-id")).IsFalse();

            using HttpResponseMessage overrideResponse = await PostResponsesAsync(
                app.Client,
                "/responses",
                """{"model":"gpt-4.1","input":[{"type":"message","role":"assistant","content":"hi"}]}""",
                headers: [("x-interaction-type", "conversation-user")]);
            await Assert.That((int)overrideResponse.StatusCode).IsEqualTo(200);
            List<ResponsesCaptureEntry> entries = ReadCapture(capture);
            await Assert.That(entries[^1].HeaderValues["x-initiator"]).IsEqualTo("user");
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerSetsSubagentHeadersEvenWithConversationUser(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-responses-marker");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            const string body = """{"model":"gpt-4.1","input":[{"type":"message","role":"user","content":"before __SUBAGENT_MARKER__{\"agent_id\":\"agent\\t9\",\"session_id\":\"sess\\t9\"} after"}],"instructions":"__SUBAGENT_MARKER__{\"agent_id\":\"agent\\t9\",\"session_id\":\"sess\\t9\"}"}""";
            using HttpResponseMessage response = await PostResponsesAsync(
                app.Client,
                "/responses",
                body,
                headers: [("x-interaction-type", "conversation-user")]);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            ResponsesCaptureEntry call = await LastResponsesCaptureAsync(capture, ct);
            await Assert.That(call.HeaderValues["x-interaction-type"]).IsEqualTo("conversation-subagent");
            await Assert.That(call.HeaderValues["x-agent-task-id"]).IsEqualTo("agent\t9");
            await Assert.That(call.HeaderValues["x-client-session-id"]).IsEqualTo("sess\t9");
            await Assert.That(call.HeaderValues["x-initiator"]).IsEqualTo("agent");
            await Assert.That(call.Body.Contains("__SUBAGENT_MARKER__", StringComparison.Ordinal)).IsFalse();
            using JsonDocument parsed = JsonDocument.Parse(call.Body);
            await Assert.That(parsed.RootElement.TryGetProperty("instructions", out _)).IsFalse();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerHeaderValuesWithControlCharactersAreRejectedBeforeDispatch(CancellationToken ct)
    {
        int calls = 0;
        await using TestApp app = await HostFixture.StartAsync(
            wrapPrimary: RespondResponses(
                (_, _) => Task.FromResult(JsonResponse(200, """{"id":"resp_1","object":"response","status":"completed","output":[]}""")),
                () => Interlocked.Increment(ref calls)));
        foreach (string path in new[] { "/responses", "/responses/input_tokens" })
        {
            foreach (string escape in new[] { "\\r", "\\n", "\\u0000", "\\u000B", "\\f", "\\u001F", "\\u007F" })
            {
                foreach ((string field, string header) in new[]
                {
                    ("agent_id", "x-agent-task-id"),
                    ("session_id", "x-client-session-id"),
                })
                {
                    string marker = field == "agent_id"
                        ? "__SUBAGENT_MARKER__{\"agent_id\":\"a" + escape + "b\",\"session_id\":\"s\"}"
                        : "__SUBAGENT_MARKER__{\"agent_id\":\"a\",\"session_id\":\"a" + escape + "b\"}";
                    string encodedMarker = JsonEncodedText.Encode(marker).ToString();
                    string body = "{\"model\":\"gpt-4.1\",\"input\":[{\"type\":\"message\",\"role\":\"user\",\"content\":\""
                        + encodedMarker
                        + "\"}]}";
                    using HttpResponseMessage response = await PostResponsesAsync(app.Client, path, body);
                    string actual = await response.Content.ReadAsStringAsync(ct);
                    string reason = $"{path} {field} {escape}: {actual}";
                    await Assert.That((int)response.StatusCode).IsEqualTo(400).Because(reason);
                    using JsonDocument error = JsonDocument.Parse(actual);
                    JsonElement errorBody = error.RootElement.GetProperty("error");
                    await Assert.That(errorBody.GetProperty("type").GetString())
                        .IsEqualTo("invalid_request_error").Because(reason);
                    await Assert.That(string.Equals(
                        errorBody.GetProperty("message").GetString(),
                        $"The request header '{header}' contains an invalid control character.",
                        StringComparison.OrdinalIgnoreCase)).IsTrue().Because(reason);
                }
            }
        }

        await Assert.That(calls).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task VisionHeaderOnlyForInputImagesNotToolOutputs(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-responses-vision");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            const string withImage = """{"model":"gpt-4.1","input":[{"type":"message","role":"user","content":[{"type":"input_image","file_id":"file_1"}]}]}""";
            using HttpResponseMessage imageResponse = await PostResponsesAsync(app.Client, "/responses", withImage);
            await Assert.That((int)imageResponse.StatusCode).IsEqualTo(200);
            ResponsesCaptureEntry imageCall = await LastResponsesCaptureAsync(capture, ct);
            await Assert.That(imageCall.HeaderValues["copilot-vision-request"]).IsEqualTo("true");

            const string inToolOutput = """{"model":"gpt-4.1","input":[{"type":"function_call","call_id":"c","name":"f","arguments":"{}"},{"type":"function_call_output","call_id":"c","output":[{"type":"input_image","file_id":"file_1"}]}]}""";
            using HttpResponseMessage outputResponse = await PostResponsesAsync(app.Client, "/responses", inToolOutput);
            await Assert.That((int)outputResponse.StatusCode).IsEqualTo(200);
            List<ResponsesCaptureEntry> entries = ReadCapture(capture);
            await Assert.That(entries[^1].Headers.Contains("copilot-vision-request")).IsFalse();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ConfigApplyPatchOffForwardsCustomToolUnchanged(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-responses-patch-off");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                useFunctionApplyPatch: false);
            const string body = """{"model":"gpt-4.1","input":"hi","tools":[{"type":"custom","name":"apply_patch","description":"keep","format":{"type":"grammar","syntax":"lark","definition":"start: /.+/"}}]}""";
            using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", body);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            ResponsesCaptureEntry call = await LastResponsesCaptureAsync(capture, ct);
            using JsonDocument parsed = JsonDocument.Parse(call.Body);
            JsonElement tool = parsed.RootElement.GetProperty("tools")[0];
            await Assert.That(tool.GetProperty("type").GetString()).IsEqualTo("custom");
            await Assert.That(tool.GetProperty("description").GetString()).IsEqualTo("keep");
            await Assert.That(tool.TryGetProperty("parameters", out _)).IsFalse();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ConfigApplyPatchDefaultShimsCustomTool(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-responses-patch-on");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            const string body = """{"model":"gpt-4.1","input":"hi","tools":[{"type":"custom","name":"apply_patch","description":"original","format":{"type":"grammar","syntax":"lark","definition":"start: /.+/"}},{"type":"custom","name":"other","format":{"type":"text"}}]}""";
            using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", body);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            ResponsesCaptureEntry call = await LastResponsesCaptureAsync(capture, ct);
            using JsonDocument parsed = JsonDocument.Parse(call.Body);
            JsonElement tool = parsed.RootElement.GetProperty("tools")[0];
            await Assert.That(tool.GetProperty("type").GetString()).IsEqualTo("function");
            await Assert.That(tool.GetProperty("name").GetString()).IsEqualTo("apply_patch");
            await Assert.That(tool.GetProperty("strict").GetBoolean()).IsFalse();
            JsonElement other = parsed.RootElement.GetProperty("tools")[1];
            await Assert.That(other.GetProperty("type").GetString()).IsEqualTo("custom");
            await Assert.That(other.GetProperty("name").GetString()).IsEqualTo("other");
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LegacyFieldsUpgradedAndDroppedOnHost(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-responses-legacy");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            const string body = """{"model":"gpt-4.1","input":"hi","reasoning":{"generate_summary":"concise"},"prompt_cache_retention":"24h"}""";
            using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", body);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            ResponsesCaptureEntry call = await LastResponsesCaptureAsync(capture, ct);
            using JsonDocument parsed = JsonDocument.Parse(call.Body);
            JsonElement root = parsed.RootElement;
            await Assert.That(root.TryGetProperty("prompt_cache_retention", out _)).IsFalse();
            await Assert.That(root.GetProperty("reasoning").TryGetProperty("generate_summary", out _)).IsFalse();
            await Assert.That(root.GetProperty("reasoning").GetProperty("summary").GetString()).IsEqualTo("concise");
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LegacyPromptAndConnectorIdRejectedBeforeDispatch(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-responses-legacy-reject");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            using HttpResponseMessage promptResponse = await PostResponsesAsync(
                app.Client,
                "/responses",
                """{"model":"gpt-4.1","input":"hi","prompt":{"id":"p"}}""");
            await Assert.That((int)promptResponse.StatusCode).IsEqualTo(400);
            using JsonDocument promptBody = await ReadJsonAsync(promptResponse, ct);
            JsonElement promptError = promptBody.RootElement.GetProperty("error");
            await Assert.That(promptError.GetProperty("message").GetString()).IsEqualTo("The prompt field is not supported by the Responses API.");
            await Assert.That(promptError.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
            await Assert.That(promptError.GetProperty("param").GetString()).IsEqualTo("prompt");

            using HttpResponseMessage connectorResponse = await PostResponsesAsync(
                app.Client,
                "/responses",
                """{"model":"gpt-4.1","input":"hi","tools":[{"type":"web_search"},{"type":"mcp","server_label":"m","connector_id":"c"}]}""");
            await Assert.That((int)connectorResponse.StatusCode).IsEqualTo(400);
            using JsonDocument connectorBody = await ReadJsonAsync(connectorResponse, ct);
            JsonElement connectorError = connectorBody.RootElement.GetProperty("error");
            await Assert.That(connectorError.GetProperty("param").GetString()).IsEqualTo("tools[1].connector_id");
            await Assert.That(connectorError.GetProperty("message").GetString()).IsEqualTo("The connector_id field is not supported by the Responses API.");
            await Assert.That(File.Exists(Path.Combine(capture, "never"))).IsFalse();
            await Assert.That(ReadCapture(capture).Count(entry => entry.Path == MockEndpointMap.ResponsesPath)).IsEqualTo(0);
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownAndEndpointUnsupportedModelsReturn400(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-responses-unknown-model");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            using HttpResponseMessage unknown = await PostResponsesAsync(
                app.Client,
                "/responses",
                """{"model":"GPT-4.1","input":"hi"}""");
            await Assert.That((int)unknown.StatusCode).IsEqualTo(400);
            using JsonDocument unknownBody = await ReadJsonAsync(unknown, ct);
            JsonElement unknownError = unknownBody.RootElement.GetProperty("error");
            await Assert.That(unknownError.GetProperty("message").GetString()).IsEqualTo("The selected model could not be resolved.");
            await Assert.That(unknownError.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
            await Assert.That(unknownError.GetProperty("param").GetString()).IsEqualTo("model");
            await Assert.That(unknownError.TryGetProperty("code", out _)).IsFalse();

            foreach (string model in new[] { "claude-sonnet-5", "claude-sonnet-4.5" })
            {
                using HttpResponseMessage endpoint = await PostResponsesAsync(
                    app.Client,
                    "/responses",
                    "{\"model\":\"" + model + "\",\"input\":\"hi\"}");
                await Assert.That((int)endpoint.StatusCode).IsEqualTo(400).Because(model);
                using JsonDocument endpointBody = await ReadJsonAsync(endpoint, ct);
                JsonElement error = endpointBody.RootElement.GetProperty("error");
                await Assert.That(error.GetProperty("message").GetString())
                    .IsEqualTo("The selected model does not support the responses endpoint.").Because(model);
                await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("model").Because(model);
            }

            await Assert.That(ReadCapture(capture).Count(entry => entry.Path == MockEndpointMap.ResponsesPath)).IsEqualTo(0);
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RemoteImageRejectionWinsOverUnknownModel(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-responses-remote-image");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            const string body = """{"model":"unknown-model","input":[{"type":"message","role":"user","content":[{"type":"input_image","image_url":"https://example.test/a.png"}]}]}""";
            using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", body);
            await Assert.That((int)response.StatusCode).IsEqualTo(400);
            using JsonDocument parsed = await ReadJsonAsync(response, ct);
            JsonElement error = parsed.RootElement.GetProperty("error");
            await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("input");
            await Assert.That(error.GetProperty("code").GetString()).IsEqualTo("unsupported_input_image_remote_url");
            await Assert.That(error.GetProperty("message").GetString())
                .IsEqualTo("The selected Copilot endpoint does not support external image URLs on the Responses API. Use file_id or data URL image input instead.");
            await Assert.That(ReadCapture(capture).Count(entry => entry.Path == MockEndpointMap.ResponsesPath)).IsEqualTo(0);
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DashDotModelAndReqshapeShapingOnHost(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-responses-shape");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            const string body = """
                {"model":"gpt-4-1","input":[{"type":"item_reference","id":"r"},{"type":"function_call_output","call_id":"orphan","output":"x"},{"type":"message","role":"user","content":"hi","phase":"final_answer"}],"store":true,"max_output_tokens":1,"stream":null,"tools":[{"type":"function","name":"f","strict":null,"parameters":{"type":"object","title":"drop","properties":{"title":{"type":"string","title":"inner"}},"required":["title"]}}]}
                """;
            using HttpResponseMessage response = await PostResponsesAsync(app.Client, "/responses", body);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            ResponsesCaptureEntry call = await LastResponsesCaptureAsync(capture, ct);
            using JsonDocument parsed = JsonDocument.Parse(call.Body);
            JsonElement root = parsed.RootElement;
            await Assert.That(root.GetProperty("model").GetString()).IsEqualTo("gpt-4.1");
            await Assert.That(root.GetProperty("store").GetBoolean()).IsFalse();
            await Assert.That(root.GetProperty("max_output_tokens").GetInt32()).IsEqualTo(16);
            await Assert.That(root.TryGetProperty("stream", out _)).IsFalse();
            JsonElement input = root.GetProperty("input");
            await Assert.That(input.GetArrayLength()).IsEqualTo(1);
            await Assert.That(input[0].TryGetProperty("phase", out _)).IsFalse();
            JsonElement tool = root.GetProperty("tools")[0];
            await Assert.That(tool.TryGetProperty("strict", out _)).IsFalse();
            JsonElement parameters = tool.GetProperty("parameters");
            await Assert.That(parameters.TryGetProperty("title", out _)).IsFalse();
            await Assert.That(parameters.GetProperty("properties").TryGetProperty("title", out _)).IsTrue();
            await Assert.That(parameters.GetProperty("properties").GetProperty("title").TryGetProperty("title", out _)).IsFalse();
        }
        finally
        {
            DeleteDirectory(capture);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BomIsStrippedBeforeUpstreamDispatchOnCreate(CancellationToken ct)
    {
        byte[]? captured = null;
        await using TestApp app = await HostFixture.StartAsync(
            wrapPrimary: RespondResponses(async (message, cancellationToken) =>
            {
                captured = message.Content is null
                    ? null
                    : await message.Content.ReadAsByteArrayAsync(cancellationToken);
                return JsonResponse(200, """{"id":"resp_1","object":"response","status":"completed","output":[]}""");
            }));
        byte[] body = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("""{"model":"gpt-4.1","input":"hi"}""")];
        using var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/responses") { Content = content };
        using HttpResponseMessage response = await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(captured).IsNotNull();
        bool hasBom = captured!.Length >= 3 && captured[0] == 0xEF && captured[1] == 0xBB && captured[2] == 0xBF;
        await Assert.That(hasBom).IsFalse().Because("upstream body must not carry the UTF-8 BOM");
        using JsonDocument parsed = JsonDocument.Parse(captured);
        await Assert.That(parsed.RootElement.GetProperty("model").GetString()).IsEqualTo("gpt-4.1");
        await Assert.That(parsed.RootElement.GetProperty("store").GetBoolean()).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BomIsStrippedBeforeUpstreamDispatchOnInputTokens(CancellationToken ct)
    {
        byte[]? captured = null;
        await using TestApp app = await HostFixture.StartAsync(
            wrapPrimary: RespondResponses(async (message, cancellationToken) =>
            {
                captured = message.Content is null
                    ? null
                    : await message.Content.ReadAsByteArrayAsync(cancellationToken);
                return JsonResponse(200, """{"object":"response.input_tokens","input_tokens":12}""");
            }));
        byte[] body = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("""{"input":"hi"}""")];
        using var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/responses/input_tokens") { Content = content };
        using HttpResponseMessage response = await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(captured).IsNotNull();
        bool hasBom = captured!.Length >= 3 && captured[0] == 0xEF && captured[1] == 0xBB && captured[2] == 0xBF;
        await Assert.That(hasBom).IsFalse().Because("upstream body must not carry the UTF-8 BOM");
        using JsonDocument parsed = JsonDocument.Parse(captured);
        await Assert.That(parsed.RootElement.GetProperty("input").GetString()).IsEqualTo("hi");
        await Assert.That(parsed.RootElement.GetProperty("store").GetBoolean()).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

}
