using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Wire;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class ModelRoutingPolicyParityTests
{
    private const string CompactSystem =
        "You are a helpful AI assistant tasked with summarizing conversations.";

    private const string CountCatalog = """
        {"data":[
          {"id":"count-source","supported_endpoints":["/v1/messages"],"capabilities":{"tokenizer":"o200k_base","supports":{}}},
          {"id":"small-cl100k","supported_endpoints":["/v1/messages"],"capabilities":{"tokenizer":"cl100k_base","supports":{}}}
        ]}
        """;

    private const string ExactCatalog = """
        {"data":[{"id":"exact-plain","supported_endpoints":["/chat/completions"]}]}
        """;

    private static async Task<(int Status, string Body)> PostAsync(
        TestApp app,
        string path,
        string body,
        string? anthropicBeta = null,
        CancellationToken ct = default)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        if (anthropicBeta is not null)
        {
            request.Headers.TryAddWithoutValidation("anthropic-beta", anthropicBeta);
        }

        using HttpResponseMessage response = await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct);
        return ((int)response.StatusCode, Encoding.UTF8.GetString(bytes));
    }

    private static List<string> CapturedBodies(string captureDirectory, string path) =>
        ResponsesParitySupport.ReadCapture(captureDirectory)
            .Where(entry => entry.Path == path)
            .Select(static entry => entry.Body)
            .ToList();

    private static string CapturedModel(string body)
    {
        using JsonDocument document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("model").GetString()!;
    }

    private static string ChatModelBody(string model) =>
        $$"""{"model":"{{model}}","messages":[{"role":"user","content":"hi"}]}""";

    private static string MessagesBody(string model, string system = CompactSystem, string extra = "") =>
        $$"""{"model":"{{model}}","max_tokens":16,"system":"{{system}}","messages":[{"role":"user","content":"hi"}]{{extra}}}""";

    [Test]
    public async Task ChatConfigRewriteRoutesAndCapturesTargetOnChatCompletions(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-route-rewrite");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                modelRewrites: [new ModelRewrite("legacy-model", "gpt-4.1")]);
            (int status, string body) = await PostAsync(app, "/chat/completions", ChatModelBody("legacy-model"), ct: ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            List<string> captured = CapturedBodies(capture, MockEndpointMap.ChatPath);
            await Assert.That(captured.Count).IsEqualTo(1);
            await Assert.That(CapturedModel(captured[0])).IsEqualTo("gpt-4.1");
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task GlobFirstMatchWinsEndToEnd(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-route-glob");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                modelRewrites:
                [
                    new ModelRewrite("multi-*", "gpt-4.1"),
                    new ModelRewrite("*", "claude-sonnet-4.5"),
                ]);
            (int status, string body) = await PostAsync(app, "/chat/completions", ChatModelBody("multi-x"), ct: ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            List<string> chat = CapturedBodies(capture, MockEndpointMap.ChatPath);
            await Assert.That(chat.Count).IsEqualTo(1);
            await Assert.That(CapturedModel(chat[0])).IsEqualTo("gpt-4.1");
            await Assert.That(CapturedBodies(capture, MockEndpointMap.MessagesPath).Count).IsEqualTo(0);
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task ChatFamilyFallbackOnChatCompletions(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-route-family-chat");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            (int status, string body) = await PostAsync(
                app,
                "/chat/completions",
                ChatModelBody("claude-opus-4-1-20250805"),
                ct: ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            List<string> chat = CapturedBodies(capture, MockEndpointMap.ChatPath);
            await Assert.That(chat.Count).IsEqualTo(1);
            await Assert.That(CapturedModel(chat[0])).IsEqualTo("claude-opus-5.5");
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task ResponsesFamilyFallbackOnResponses(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-route-family-responses");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            (int status, string body) = await PostAsync(
                app,
                "/responses",
                """{"model":"claude-opus-4-1-20250805","input":"hi"}""",
                ct: ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            List<string> responses = CapturedBodies(capture, MockEndpointMap.ResponsesPath);
            await Assert.That(responses.Count).IsEqualTo(1);
            await Assert.That(CapturedModel(responses[0])).IsEqualTo("claude-opus-5.5");
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task MessagesCompactRoutesToSmallAndCapturesSmallModel(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-route-compact");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                smallModel: "claude-haiku-4.5",
                compactUseSmallModel: true);
            (int status, string body) = await PostAsync(
                app,
                "/v1/messages",
                MessagesBody("claude-sonnet-4.5"),
                ct: ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            List<string> messages = CapturedBodies(capture, MockEndpointMap.MessagesPath);
            await Assert.That(messages.Count).IsEqualTo(1);
            await Assert.That(CapturedModel(messages[0])).IsEqualTo("claude-haiku-4.5");
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task Context1mBetaSkipsCompact(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-route-compact-beta");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                smallModel: "claude-haiku-4.5",
                compactUseSmallModel: true);
            (int status, string body) = await PostAsync(
                app,
                "/v1/messages",
                MessagesBody("claude-sonnet-4.5"),
                anthropicBeta: "context-1m-2025-08-07",
                ct: ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            List<string> messages = CapturedBodies(capture, MockEndpointMap.MessagesPath);
            await Assert.That(messages.Count).IsEqualTo(1);
            await Assert.That(CapturedModel(messages[0])).IsEqualTo("claude-sonnet-4.5");
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task ToolsWithoutSmallToolCallsSkipsCompact(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-route-compact-tools");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                smallModel: "claude-haiku-4.5",
                compactUseSmallModel: true);
            const string tools = ""","tools":[{"name":"lookup","input_schema":{"type":"object"}}]""";
            (int status, string body) = await PostAsync(
                app,
                "/v1/messages",
                MessagesBody("claude-sonnet-4.5", extra: tools),
                ct: ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            List<string> messages = CapturedBodies(capture, MockEndpointMap.MessagesPath);
            await Assert.That(messages.Count).IsEqualTo(1);
            await Assert.That(CapturedModel(messages[0])).IsEqualTo("claude-sonnet-4.5");
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task SmallEndpointSubsetSkipsCompact(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-route-compact-endpoints");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                smallModel: "claude-haiku-4.5",
                compactUseSmallModel: true);
            (int status, string body) = await PostAsync(
                app,
                "/v1/messages",
                MessagesBody("claude-opus-5.5"),
                ct: ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            List<string> messages = CapturedBodies(capture, MockEndpointMap.MessagesPath);
            await Assert.That(messages.Count).IsEqualTo(1);
            await Assert.That(CapturedModel(messages[0])).IsEqualTo("claude-opus-5.5");
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task MissingSystemPrefixSkipsCompact(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-route-compact-prefix");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                smallModel: "claude-haiku-4.5",
                compactUseSmallModel: true);
            (int status, string body) = await PostAsync(
                app,
                "/v1/messages",
                MessagesBody("claude-sonnet-4.5", system: "You are a helpful assistant."),
                ct: ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            List<string> messages = CapturedBodies(capture, MockEndpointMap.MessagesPath);
            await Assert.That(messages.Count).IsEqualTo(1);
            await Assert.That(CapturedModel(messages[0])).IsEqualTo("claude-sonnet-4.5");
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task CountTokensAppliesRewriteDashDotButNeverCompact(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(
            modelsBody: CountCatalog,
            modelRewrites: [new ModelRewrite("legacy-count", "count-source")],
            smallModel: "small-cl100k",
            compactUseSmallModel: true);

        const string content =
            "你好世界，这是一个用于区分两种分词器的测试文本。مرحبا بالعالم，こんにちは世界。";
        string Body(string model) =>
            $$"""{"model":"{{model}}","max_tokens":16,"system":"{{CompactSystem}}","messages":[{"role":"user","content":"{{content}}"}]}""";

        static async Task<long> CountAsync(TestApp app, string body, CancellationToken ct)
        {
            (int status, string responseBody) = await PostAsync(app, "/v1/messages/count_tokens", body, ct: ct);
            await Assert.That(status).IsEqualTo(200).Because(responseBody);
            using JsonDocument document = JsonDocument.Parse(responseBody);
            return document.RootElement.GetProperty("input_tokens").GetInt64();
        }

        long rewritten = await CountAsync(app, Body("legacy-count"), ct);
        long source = await CountAsync(app, Body("count-source"), ct);
        long small = await CountAsync(app, Body("small-cl100k"), ct);

        await Assert.That(rewritten).IsEqualTo(source);
        await Assert.That(small).IsNotEqualTo(source).Because("tokenizers must differ to catch compact routing");
    }

    [Test]
    public async Task PatchOutcomeModelTraceReportsStepsAndUpstreamCarriesFinalModel(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-route-trace");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                modelRewrites: [new ModelRewrite("legacy-model", "gpt-4.1")]);
            var runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
            var context = new DefaultHttpContext();
            context.Request.Method = "POST";
            context.Request.Path = "/chat/completions";
            context.Request.ContentType = "application/json";
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(ChatModelBody("legacy-model")));
            context.RequestAborted = ct;
            context.Response.Body = new MemoryStream();

            PatchOutcome outcome = await runner.ExecuteAsync(context, ClientProtocol.OpenAiChat, ct)
                ?? throw new InvalidOperationException("Chat did not produce an outcome.");

            await Assert.That(outcome.ModelTrace.Count).IsEqualTo(1);
            await Assert.That(outcome.ModelTrace[0].TagText).IsEqualTo("CONFIG_REWRITE");
            await Assert.That(outcome.ModelTrace[0].From).IsEqualTo("legacy-model");
            await Assert.That(outcome.ModelTrace[0].To).IsEqualTo("gpt-4.1");
            await Assert.That(context.Response.StatusCode).IsEqualTo(200);
            List<string> chat = CapturedBodies(capture, MockEndpointMap.ChatPath);
            await Assert.That(chat.Count).IsEqualTo(1);
            await Assert.That(CapturedModel(chat[0])).IsEqualTo("gpt-4.1");
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task NoConfigExactModelLeavesBytesAndTraceUnchanged(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-route-exact");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture, modelsBody: ExactCatalog);
            var runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
            const string requestBody = """{"model":"exact-plain","messages":[{"role":"user","content":"hi"}]}""";
            var context = new DefaultHttpContext();
            context.Request.Method = "POST";
            context.Request.Path = "/chat/completions";
            context.Request.ContentType = "application/json";
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(requestBody));
            context.RequestAborted = ct;
            context.Response.Body = new MemoryStream();

            PatchOutcome outcome = await runner.ExecuteAsync(context, ClientProtocol.OpenAiChat, ct)
                ?? throw new InvalidOperationException("Chat did not produce an outcome.");

            await Assert.That(outcome.ModelTrace.Count).IsEqualTo(0);
            await Assert.That(outcome.Selection.Decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
            await Assert.That(context.Response.StatusCode).IsEqualTo(200);
            List<string> chat = CapturedBodies(capture, MockEndpointMap.ChatPath);
            await Assert.That(chat.Count).IsEqualTo(1);
            await Assert.That(chat[0]).IsEqualTo(requestBody);
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }
}
