using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.MessagesCountTokens;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.ModelRoutingPolicy;
using Ghcp.Kernel.Wire;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

public sealed class CompactModelRoutingTests
{
    private static async Task<(ModelResolutionResult Result, MessagesRoutingFacts Facts)> AssertCaseAsync(
        string caseName,
        CancellationToken ct)
    {
        JsonElement root = ModelRoutingFixture.Read("compact.cases.json");
        JsonElement fixtureCase = root.GetProperty("cases").GetProperty(caseName);
        ModelCatalog catalog = await ModelRoutingFixture.CreateCatalogAsync(root.GetProperty("catalog"), ct);
        JsonElement request = fixtureCase.GetProperty("request");
        string source = request.GetProperty("model").GetString()!;
        string? small = fixtureCase.TryGetProperty("smallModel", out JsonElement smallElement)
            && smallElement.ValueKind == JsonValueKind.String
                ? smallElement.GetString()
                : null;
        string? beta = fixtureCase.TryGetProperty("beta", out JsonElement betaElement)
            && betaElement.ValueKind == JsonValueKind.String
                ? betaElement.GetString()
                : null;
        bool enabled = fixtureCase.GetProperty("compactUseSmallModel").GetBoolean();
        MessagesRoutingFacts facts = ModelRoutingFixture.MessagesFacts(request, beta);
        ModelRoutingOptions options = ModelRoutingFixture.Options(small, enabled);
        ModelResolutionResult result = ModelRoutingResolver.Resolve(
            ModelRoutingFixture.CreateResolver(catalog),
            catalog,
            options,
            source,
            ModelResolutionScope.Messages,
            facts);

        string expected = fixtureCase.GetProperty("expectedModel").GetString()!;
        bool routed = !string.Equals(expected, source, StringComparison.Ordinal);
        await Assert.That(result.RequestedModel).IsEqualTo(source).Because(caseName);
        await Assert.That(result.ResolvedModel).IsEqualTo(expected).Because(caseName);
        ModelTraceStep? compact = result.Steps.LastOrDefault(static step => step.TagText == "COMPACT");
        await Assert.That(compact is not null).IsEqualTo(routed).Because(caseName);
        if (routed)
        {
            await Assert.That(compact!.From).IsEqualTo(source).Because(caseName);
            await Assert.That(compact.To).IsEqualTo(expected).Because(caseName);
            await Assert.That(result.Model).IsNotNull().Because(caseName);
            await Assert.That(result.Model!.Id.GetString()).IsEqualTo(expected).Because(caseName);
            await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Exact).Because(caseName);
        }

        return (result, facts);
    }

    private static async Task<long> SendCountAsync(
        ModelCatalog catalog,
        ModelRoutingOptions options,
        byte[] body,
        CancellationToken ct)
    {
        var accessor = CodecRuntimeFixture.Accessor(catalog);
        var handler = new MessagesCountTokensHandler(new ModelResolver(accessor), accessor, options);
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/v1/messages/count_tokens";
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(body);
        context.Response.Body = new MemoryStream();

        await handler.HandleAsync(context);

        await Assert.That(context.Response.StatusCode).IsEqualTo(200).Because(
            Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray()));
        using JsonDocument document = JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray());
        return document.RootElement.GetProperty("input_tokens").GetInt64();
    }

    [Test, Timeout(10_000)]
    public async Task StringSystemPrefixRoutesToSmall(CancellationToken ct)
    {
        (ModelResolutionResult result, MessagesRoutingFacts facts) = await AssertCaseAsync("string-system-prefix", ct);
        await Assert.That(facts.CompactSystemPromptStart).IsTrue();
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-haiku-4.5");
        await Assert.That(result.Steps[^1].TagText).IsEqualTo("COMPACT");
        await Assert.That(result.Steps[^1].From).IsEqualTo("claude-sonnet-4.5");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ArrayTextBlockPrefixRoutesToSmall(CancellationToken ct)
    {
        (ModelResolutionResult result, MessagesRoutingFacts facts) = await AssertCaseAsync("array-system-prefix", ct);
        await Assert.That(facts.CompactSystemPromptStart).IsTrue();
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-haiku-4.5");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SystemPrefixMidTextDoesNotRoute(CancellationToken ct)
    {
        (ModelResolutionResult result, MessagesRoutingFacts facts) = await AssertCaseAsync("prefix-mid-text", ct);
        await Assert.That(facts.CompactSystemPromptStart).IsFalse();
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-sonnet-4.5");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NoSmallModelDoesNotRoute(CancellationToken ct)
    {
        await AssertCaseAsync("no-small-model", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CompactUseSmallModelFalseDoesNotRoute(CancellationToken ct)
    {
        await AssertCaseAsync("compact-disabled", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ContextBetaSkipsCompact(CancellationToken ct)
    {
        await AssertCaseAsync("beta-1m", ct);
        await Assert.That(ContextBetaParser.ExtendsContext("context-1m-2025-08-07")).IsTrue();
        await Assert.That(ContextBetaParser.ExtendsContext("context-200k-2026-01-01")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ContextBeta200kSkipsCompact(CancellationToken ct)
    {
        (ModelResolutionResult result, _) = await AssertCaseAsync("beta-200k", ct);
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-sonnet-4.5");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnrelatedBetaDoesNotSkipCompact(CancellationToken ct)
    {
        (ModelResolutionResult result, _) = await AssertCaseAsync("beta-unrelated", ct);
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-haiku-4.5");
        await Assert.That(ContextBetaParser.ExtendsContext("prompt-caching-2024-07-31")).IsFalse();
        await Assert.That(ContextBetaParser.ExtendsContext("context-1x-2025-01-01")).IsFalse();
        await Assert.That(ContextBetaParser.ExtendsContext("context-m-2025")).IsFalse();
        await Assert.That(ContextBetaParser.ExtendsContext("context-1m")).IsFalse();
        await Assert.That(ContextBetaParser.ExtendsContext(null)).IsFalse();
        await Assert.That(ContextBetaParser.ExtendsContext(string.Empty)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SmallEndpointSubsetRejected(CancellationToken ct)
    {
        (ModelResolutionResult result, _) = await AssertCaseAsync("small-endpoint-subset", ct);
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-opus-5.5");
        await Assert.That(result.Steps.Any(static step => step.TagText == "COMPACT")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SmallEndpointSupersetAccepted(CancellationToken ct)
    {
        (ModelResolutionResult result, _) = await AssertCaseAsync("small-endpoint-superset", ct);
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-haiku-4.5");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ToolsWithoutSmallToolCallsRejected(CancellationToken ct)
    {
        (ModelResolutionResult result, MessagesRoutingFacts facts) = await AssertCaseAsync("tools-without-tool-calls", ct);
        await Assert.That(facts.HasTools).IsTrue();
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-sonnet-4.5");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ThinkingWithoutSmallAdaptiveThinkingRejected(CancellationToken ct)
    {
        (ModelResolutionResult result, MessagesRoutingFacts facts) = await AssertCaseAsync("thinking-without-adaptive", ct);
        await Assert.That(facts.HasThinking).IsTrue();
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-sonnet-4.5");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task VisionWithoutSmallVisionRejected(CancellationToken ct)
    {
        (ModelResolutionResult result, MessagesRoutingFacts facts) = await AssertCaseAsync("vision-without-vision", ct);
        await Assert.That(facts.HasVision).IsTrue();
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-sonnet-4.5");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonMessagesScopesAndCountTokensNeverCompact(CancellationToken ct)
    {
        JsonElement root = ModelRoutingFixture.Read("compact.cases.json");
        ModelCatalog catalog = await ModelRoutingFixture.CreateCatalogAsync(root.GetProperty("catalog"), ct);
        JsonElement sourceCase = root.GetProperty("cases").GetProperty("string-system-prefix");
        JsonElement sourceRequest = sourceCase.GetProperty("request");
        string sourceModel = sourceRequest.GetProperty("model").GetString()!;
        MessagesRoutingFacts facts = ModelRoutingFixture.MessagesFacts(sourceRequest, beta: null);
        ModelRoutingOptions options = ModelRoutingFixture.Options("claude-haiku-4.5", compactUseSmallModel: true);
        ModelResolver resolver = ModelRoutingFixture.CreateResolver(catalog);

        foreach (ModelResolutionScope scope in new[] { ModelResolutionScope.Chat, ModelResolutionScope.Responses })
        {
            ModelResolutionResult scoped = ModelRoutingResolver.Resolve(
                resolver,
                catalog,
                options,
                sourceModel,
                scope,
                facts);
            await Assert.That(scoped.ResolvedModel).IsEqualTo(sourceModel).Because(scope.ToString());
            await Assert.That(scoped.Steps.Any(static step => step.TagText == "COMPACT")).IsFalse()
                .Because(scope.ToString());
        }

        JsonElement countCase = root.GetProperty("cases").GetProperty("count-tokens");
        string smallModel = countCase.GetProperty("smallModel").GetString()!;
        ModelRoutingOptions compactOptions = ModelRoutingFixture.Options(smallModel, compactUseSmallModel: true);
        JsonObject countPayload = JsonNode.Parse(countCase.GetProperty("request").GetRawText())!.AsObject();
        byte[] compactBody = Encoding.UTF8.GetBytes(countPayload.ToJsonString());
        long baseline = await SendCountAsync(catalog, ModelRoutingOptions.Empty, compactBody, ct);
        long counted = await SendCountAsync(catalog, compactOptions, compactBody, ct);
        await Assert.That(counted).IsEqualTo(baseline);

        JsonObject smallPayload = JsonNode.Parse(countCase.GetProperty("request").GetRawText())!.AsObject();
        smallPayload["model"] = smallModel;
        byte[] smallBody = Encoding.UTF8.GetBytes(smallPayload.ToJsonString());
        long smallCount = await SendCountAsync(catalog, ModelRoutingOptions.Empty, smallBody, ct);
        await Assert.That(smallCount).IsNotEqualTo(baseline).Because("tokenizers must differ to catch count_tokens routing");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
