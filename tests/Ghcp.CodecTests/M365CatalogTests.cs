using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.M365Target;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.UpstreamDispatch;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

public sealed class M365CatalogTests
{
    [Test, Timeout(10_000)]
    public async Task OracleCatalogCasesMatchNormalizationByteForByte(CancellationToken ct)
    {
        foreach (JsonElement row in M365TestSupport.Oracle.RootElement.GetProperty("catalogCases").EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            string name = row.GetProperty("name").GetString()!;
            if (row.TryGetProperty("expectedError", out JsonElement expectedError))
            {
                ModelCatalogException? error = Assert.Throws<ModelCatalogException>(() => M365Catalog.Normalize(row.GetProperty("input")));
                await Assert.That(error!.Message).IsEqualTo(expectedError.GetString()).Because(name);
            }
            else
            {
                List<CopilotModel> models = M365Catalog.Normalize(row.GetProperty("input"));
                await Assert.That(M365TestSupport.ProjectJson(models)).IsEqualTo(row.GetProperty("expectedJson").GetString())
                    .Because(name);
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task MessagesModelsGetOutputCeilingGptModelsDoNot(CancellationToken ct)
    {
        List<CopilotModel> models = M365Catalog.NormalizeText(
            """{"data":[{"id":"claude-opus-5.5","supported_endpoints":["/v1/messages"]},{"id":"gpt-5.2","supported_endpoints":["/responses"]}]}""");

        await Assert.That(models.Single(model => model.Id.GetString() == "claude-opus-5.5")
            .Capabilities!.Limits!.MaxOutputTokens.GetInt64()).IsEqualTo(128_000);
        await Assert.That(models.Single(model => model.Id.GetString() == "gpt-5.2")
            .Capabilities!.Limits!.MaxOutputTokens.ValueKind).IsEqualTo(JsonValueKind.Undefined);
        await Assert.That(models[1].Capabilities!.Limits!.MaxOutputTokens.ValueKind).IsEqualTo(JsonValueKind.Undefined);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ContextLimitsCopyToPromptAndAdvertisesReasoningEffort(CancellationToken ct)
    {
        List<CopilotModel> models = M365Catalog.NormalizeText(
            """
            {"data":[{"id":"claude-opus-5.5","supported_endpoints":["/v1/messages"],
              "capabilities":{"limits":{"max_context_window_tokens":546000},"supports":{"reasoning_effort":["low","high"]}}}]}
            """);

        CopilotModelCapabilities capabilities = models.Single().Capabilities!;
        await Assert.That(capabilities.Limits!.MaxContextWindowTokens.GetInt64()).IsEqualTo(546_000);
        await Assert.That(capabilities.Limits!.MaxPromptTokens.GetInt64()).IsEqualTo(546_000);
        await Assert.That(string.Join(",", capabilities.Supports!.ReasoningEffort!)).IsEqualTo("low,high");
        await Assert.That(capabilities.Tokenizer.GetString()).IsEqualTo("cl100k_base");
        await Assert.That(capabilities.Family.GetString()).IsEqualTo("claude-opus-5.5");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DropsEntriesWithoutServedEndpoint(CancellationToken ct)
    {
        List<CopilotModel> models = M365Catalog.NormalizeText(
            """
            {"data":[{"id":"chat-only","supported_endpoints":["/chat/completions"]},
              {"id":"no-endpoints","supported_endpoints":[]},
              {"id":"mixed","supported_endpoints":["/chat/completions","/v1/messages","/responses"]}]}
            """);

        await Assert.That(models.Count).IsEqualTo(1);
        await Assert.That(models[0].Id.GetString()).IsEqualTo("mixed");
        await Assert.That(string.Join(",", models[0].SupportedEndpoints!)).IsEqualTo("/v1/messages,/responses");
        await Assert.That(models.Any(model => model.SupportedEndpoints!.Contains("/chat/completions"))).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptyCatalogThrowsExactMessage(CancellationToken ct)
    {
        ModelCatalogException? error = Assert.Throws<ModelCatalogException>(() => M365Catalog.NormalizeText("""{"data":[]}"""));
        ModelCatalogException? chatOnly = Assert.Throws<ModelCatalogException>(() => M365Catalog.NormalizeText(
            """{"data":[{"id":"x","supported_endpoints":["/chat/completions"]}]}"""));

        await Assert.That(error!.Message).IsEqualTo("M365 model catalog returned no /v1/messages or /responses models");
        await Assert.That(chatOnly!.Message).IsEqualTo("M365 model catalog returned no /v1/messages or /responses models");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FetchUsesSelectedEndpointAndBearerProfile(CancellationToken ct)
    {
        var handler = new M365CatalogRecordingHandler(_ => Json(ModelsJson()));
        var catalog = new M365Catalog();
        string endpoint = "https://df.loki.delve.office.com/api/v1/llmapi";

        await catalog.LoadAsync(
            M365TestSupport.Dispatcher(handler),
            M365TestSupport.Bearer(endpoint),
            timeout: null,
            ct);

        await Assert.That(handler.Requests.Single().Uri.AbsoluteUri).IsEqualTo(endpoint + "/models");
        await Assert.That(handler.Requests.Single().Method).IsEqualTo("GET");
        await Assert.That(handler.Requests.Single().Headers["Authorization"]).IsEqualTo("Bearer FAKE-M365-TEST-TOKEN");
        await Assert.That(handler.Requests.Single().Headers["anthropic-version"]).IsEqualTo("2023-06-01");
        await Assert.That(handler.Requests.Single().Headers.ContainsKey("x-github-api-version")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FetchNormalizesGatewayPayloadThroughSourceGen(CancellationToken ct)
    {
        JsonElement live = M365TestSupport.Oracle.RootElement.GetProperty("catalogCases")[0];
        string payload = live.GetProperty("input").GetRawText();
        var handler = new M365CatalogRecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        });
        var catalog = new M365Catalog();

        ModelCatalogLoadResult result = await catalog.LoadAsync(
            M365TestSupport.Dispatcher(handler),
            M365TestSupport.Bearer(),
            timeout: null,
            ct);

        await Assert.That(result.Models.Count).IsEqualTo(10);
        await Assert.That(M365TestSupport.ProjectJson(result.Models))
            .IsEqualTo(live.GetProperty("expectedJson").GetString());
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FetchAppliesTenSecondCatalogTimeout(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new BlockingHandler(entered);
        var catalog = new M365Catalog();
        Task<ModelCatalogLoadResult> pending = catalog.LoadAsync(
            M365TestSupport.Dispatcher(handler, time),
            M365TestSupport.Bearer(),
            timeout: null,
            ct);

        await entered.Task.WaitAsync(ct);
        time.Advance(TimeSpan.FromSeconds(9));
        await Assert.That(pending.IsCompleted).IsFalse();
        time.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await pending.WaitAsync(ct));
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FetchDoesNotUseGitHubModelsPath(CancellationToken ct)
    {
        var handler = new M365CatalogRecordingHandler(_ => Json(ModelsJson()));
        var catalog = new M365Catalog();

        await catalog.LoadAsync(
            M365TestSupport.Dispatcher(handler),
            M365TestSupport.Bearer(),
            timeout: null,
            ct);

        await Assert.That(handler.Requests.Single().Uri.AbsolutePath)
            .IsEqualTo("/api/v1/llmapi/models");
        await Assert.That(handler.Requests.Single().Uri.AbsolutePath).IsNotEqualTo("/models");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StaticFallbackMatchesOracleByteForByte(CancellationToken ct)
    {
        string expected = M365TestSupport.Oracle.RootElement
            .GetProperty("staticFallback").GetProperty("expectedJson").GetString()!;

        await Assert.That(M365TestSupport.ProjectJson(M365CatalogFallbacks.Models)).IsEqualTo(expected);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StaticFallbackHasExactlyFiveClaudeModelsWithExpectedLimits(CancellationToken ct)
    {
        IReadOnlyList<CopilotModel> models = M365CatalogFallbacks.Models;

        await Assert.That(string.Join(",", models.Select(model => model.Id.GetString())))
            .IsEqualTo("claude-opus-5.5,claude-opus-5,claude-sonnet-5.5,claude-sonnet-5,claude-haiku-5.5");
        await Assert.That(models.All(model => model.Capabilities!.Limits!.MaxOutputTokens.GetInt64() == 128_000)).IsTrue();
        foreach (CopilotModel model in models)
        {
            bool is55 = model.Id.GetString()!.EndsWith(".5", StringComparison.Ordinal);
            JsonElement context = model.Capabilities!.Limits!.MaxContextWindowTokens;
            await Assert.That(context.ValueKind == JsonValueKind.Number).IsEqualTo(is55).Because(model.Id.GetString()!);
            if (is55)
            {
                await Assert.That(context.GetInt64()).IsEqualTo(1_000_000);
                await Assert.That(model.Capabilities.Limits.MaxPromptTokens.GetInt64()).IsEqualTo(1_000_000);
            }
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StaticFallbackAdvertisesMessagesOnly(CancellationToken ct)
    {
        foreach (CopilotModel model in M365CatalogFallbacks.Models)
        {
            await Assert.That(string.Join(",", model.SupportedEndpoints!)).IsEqualTo("/v1/messages");
            await Assert.That(model.Capabilities!.Tokenizer.GetString()).IsEqualTo("cl100k_base");
            await Assert.That(model.Capabilities.Family.GetString()).IsEqualTo(model.Id.GetString());
            await Assert.That(model.Vendor.GetString()).IsEqualTo("anthropic");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FamilyFallbackMapMatchesOracle(CancellationToken ct)
    {
        foreach (JsonElement row in M365TestSupport.Oracle.RootElement.GetProperty("familyFallbacks").EnumerateArray())
        {
            string id = row.GetProperty("id").GetString()!;
            JsonElement mapped = row.GetProperty("mapped");
            bool resolved = M365CatalogFallbacks.TryResolve(id, out string result);
            if (mapped.ValueKind == JsonValueKind.String)
            {
                await Assert.That(resolved).IsTrue().Because(id);
                await Assert.That(result).IsEqualTo(mapped.GetString()!).Because(id);
            }
            else
            {
                await Assert.That(resolved).IsFalse().Because(id);
            }
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnadvertisedFamilyPrefixesResolveTo55(CancellationToken ct)
    {
        await Assert.That(M365CatalogFallbacks.TryResolve("claude-opus-4.5", out string opus)).IsTrue();
        await Assert.That(opus).IsEqualTo("claude-opus-5.5");
        await Assert.That(M365CatalogFallbacks.TryResolve("claude-sonnet-4", out string sonnet)).IsTrue();
        await Assert.That(sonnet).IsEqualTo("claude-sonnet-5.5");
        await Assert.That(M365CatalogFallbacks.TryResolve("claude-haiku-4.5", out string haiku)).IsTrue();
        await Assert.That(haiku).IsEqualTo("claude-haiku-5.5");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownAndGptIdsStayUnmapped(CancellationToken ct)
    {
        await Assert.That(M365CatalogFallbacks.TryResolve("gpt-5.2", out _)).IsFalse();
        await Assert.That(M365CatalogFallbacks.TryResolve("gemini-2.5", out _)).IsFalse();
        await Assert.That(M365CatalogFallbacks.TryResolve("claude-unknown-1", out _)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InvalidJsonThrowsModelCatalogException(CancellationToken ct)
    {
        var handler = new M365CatalogRecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("not json", Encoding.UTF8, "application/json"),
        });
        var catalog = new M365Catalog();

        ModelCatalogException? error = await Assert.ThrowsAsync<ModelCatalogException>(async () =>
            await catalog.LoadAsync(M365TestSupport.Dispatcher(handler), M365TestSupport.Bearer(), null, ct));
        await Assert.That(error!.Message).Contains("the M365 model catalog is not valid JSON");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GatewayErrorThrowsUpstreamFailure(CancellationToken ct)
    {
        var handler = new M365CatalogRecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent("""{"error":{"message":"missing","type":"upstream_error"}}""", Encoding.UTF8, "application/json"),
        });
        var catalog = new M365Catalog();

        UpstreamFailureException? error = await Assert.ThrowsAsync<UpstreamFailureException>(async () =>
            await catalog.LoadAsync(M365TestSupport.Dispatcher(handler), M365TestSupport.Bearer(), null, ct));
        await Assert.That(error!.StatusCode).IsEqualTo(404);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task Catalog401And403ReportAccessDeniedMessage(CancellationToken ct)
    {
        foreach (HttpStatusCode status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden })
        {
            var handler = new M365CatalogRecordingHandler(_ => new HttpResponseMessage(status)
            {
                Content = new StringContent("""{"error":{"message":"denied","type":"upstream_error"}}""", Encoding.UTF8, "application/json"),
            });
            var catalog = new M365Catalog();

            M365CatalogAccessDeniedException? error = await Assert.ThrowsAsync<M365CatalogAccessDeniedException>(async () =>
                await catalog.LoadAsync(M365TestSupport.Dispatcher(handler), M365TestSupport.Bearer(), null, ct));
            await Assert.That(error!.Status).IsEqualTo((int)status);
            await Assert.That(error.Message).IsEqualTo(
                $"M365 model catalog request failed with {(int)status}; select a work account with gateway access and a Copilot subscription");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string ModelsJson() =>
        """{"data":[{"id":"claude-opus-5.5","name":"Claude Opus 5.5","publisher":"Anthropic","supported_endpoints":["/v1/messages"]}]}""";

    private sealed class M365CatalogRecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal List<(Uri Uri, string Method, Dictionary<string, string> Headers)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Headers)
            {
                headers[header.Key] = string.Join(",", header.Value);
            }

            if (request.Content is not null)
            {
                foreach (var header in request.Content.Headers)
                {
                    headers[header.Key] = string.Join(",", header.Value);
                }
            }

            Requests.Add((request.RequestUri!, request.Method.Method, headers));
            return Task.FromResult(respond(request));
        }
    }

    private sealed class BlockingHandler(TaskCompletionSource entered) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            entered.TrySetResult();
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration registration =
                cancellationToken.Register(static state => ((TaskCompletionSource)state!).TrySetCanceled(), stopped);
            await stopped.Task;
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
