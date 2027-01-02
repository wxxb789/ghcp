using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

public sealed class MessagesLegacyUpgradeTests
{
    private const string CatalogJson = """
        {"data":[{"id":"claude-opus-5.5","supported_endpoints":["/v1/messages"],"capabilities":{"supports":{"reasoning_effort":["low","medium","high"],"adaptive_thinking":true,"structured_outputs":true},"limits":{"max_output_tokens":32000}}},{"id":"claude-sonnet-4.5","supported_endpoints":["/v1/messages"],"capabilities":{"supports":{},"limits":{}}}]}
        """;

    [Test, Timeout(10_000)]
    public async Task NullLegacyFormatIsRemovedAndCountedLossy(CancellationToken ct)
    {
        LegacyProbe probe = await RunAsync("""{"model":"claude-opus-5.5","max_tokens":100,"output_format":null,"messages":[{"role":"user","content":"hi"}]}""");
        await Assert.That(probe.Dom).IsEqualTo("""{"model":"claude-opus-5.5","max_tokens":100,"messages":[{"role":"user","content":"hi"}]}""");
        await Assert.That(probe.Effects.Contains("lossy_field_ignored:output_format")).IsTrue();
        await Assert.That(probe.Effects.Contains("deprecated_field_upgraded:output_format")).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StrictLegacyFormatMovesIntoOutputConfig(CancellationToken ct)
    {
        LegacyProbe probe = await RunAsync("""{"model":"claude-opus-5.5","max_tokens":100,"output_format":{"type":"json_schema","schema":{"type":"object"}},"messages":[{"role":"user","content":"hi"}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Dom);
        await Assert.That(body.RootElement.TryGetProperty("output_format", out _)).IsFalse();
        JsonElement format = body.RootElement.GetProperty("output_config").GetProperty("format");
        await Assert.That(format.GetProperty("type").GetString()).IsEqualTo("json_schema");
        await Assert.That(format.GetProperty("schema").GetProperty("type").GetString()).IsEqualTo("object");
        await Assert.That(probe.Effects.Contains("deprecated_field_upgraded:output_format")).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task ExistingOutputConfigEffortIsPreserved(CancellationToken ct)
    {
        LegacyProbe probe = await RunAsync("""{"model":"claude-opus-5.5","max_tokens":100,"output_format":{"type":"json_schema","schema":{}},"output_config":{"effort":"medium"},"messages":[{"role":"user","content":"hi"}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Dom);
        JsonElement config = body.RootElement.GetProperty("output_config");
        await Assert.That(config.GetProperty("effort").GetString()).IsEqualTo("medium");
        await Assert.That(config.GetProperty("format").GetProperty("type").GetString()).IsEqualTo("json_schema");
        await Assert.That(body.RootElement.TryGetProperty("output_format", out _)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CurrentFormatWinsAndLegacyCopyIsRemoved(CancellationToken ct)
    {
        LegacyProbe probe = await RunAsync("""{"model":"claude-opus-5.5","max_tokens":100,"output_format":{"type":"json_schema","schema":{"legacy":true}},"output_config":{"effort":"low","format":{"type":"json_schema","schema":{"current":true}}},"messages":[{"role":"user","content":"hi"}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Dom);
        await Assert.That(body.RootElement.TryGetProperty("output_format", out _)).IsFalse();
        JsonElement format = body.RootElement.GetProperty("output_config").GetProperty("format");
        await Assert.That(format.GetProperty("schema").GetProperty("current").GetBoolean()).IsTrue();
        await Assert.That(format.GetProperty("schema").TryGetProperty("legacy", out _)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NullCurrentFormatIsRejectedWith400EvenWithLegacyFormat(CancellationToken ct)
    {
        byte[] body = Encoding.UTF8.GetBytes("""{"model":"claude-opus-5.5","max_tokens":100,"output_format":{"type":"json_schema","schema":{"legacy":true}},"output_config":{"effort":"low","format":null},"messages":[{"role":"user","content":"hi"}]}""");
        AnthropicMessagesValidationResult result = AnthropicMessagesRequestValidator.Validate(body, "application/json");
        await Assert.That(result.Facts).IsNull();
        await Assert.That(result.Error!.HttpStatus).IsEqualTo(400);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonStrictLegacyFormatIsRejectedWith400(CancellationToken ct)
    {
        byte[] body = Encoding.UTF8.GetBytes("""{"model":"claude-opus-5.5","max_tokens":100,"output_format":{"type":"text"},"messages":[{"role":"user","content":"hi"}]}""");
        AnthropicMessagesValidationResult result = AnthropicMessagesRequestValidator.Validate(body, "application/json");
        await Assert.That(result.Facts).IsNull();
        await Assert.That(result.Error!.HttpStatus).IsEqualTo(400);
        await Assert.That(result.Error.Param).IsEqualTo("anthropic.messages");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DescriptionInLegacyFormatIsAcceptedByValidatorThenRejectedByDecision(CancellationToken ct)
    {
        byte[] body = Encoding.UTF8.GetBytes("""{"model":"claude-opus-5.5","max_tokens":100,"output_format":{"type":"json_schema","schema":{},"description":"x"},"messages":[{"role":"user","content":"hi"}]}""");
        AnthropicMessagesValidationResult result = AnthropicMessagesRequestValidator.Validate(body, "application/json");
        await Assert.That(result.Error).IsNull();
        ModelResolver resolver = await CreateResolverAsync();
        ModelResolutionResult resolution = resolver.Resolve(result.Facts!.Model, ModelResolutionScope.Messages);
        WireSelection decision = WireSelector.Select(
            Ghcp.Kernel.Wire.ClientProtocol.AnthropicMessages,
            result.Facts.GenericFacts,
            new ModelProfile(resolution.Model, resolution.Reason));
        await Assert.That(decision.Rejection).IsNotNull();
        await Assert.That(decision.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(decision.Rejection.Param).IsEqualTo("output_config.format");
        await Assert.That(decision.Rejection.Code).IsEqualTo("unsupported_output_config_format");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NameOnEligibleLegacyFormatIsRemovedBeforeUpstream(CancellationToken ct)
    {
        LegacyProbe probe = await RunAsync("""{"model":"claude-opus-5.5","max_tokens":100,"output_format":{"type":"json_schema","schema":{},"name":"legacy-label"},"messages":[{"role":"user","content":"hi"}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Dom);
        JsonElement format = body.RootElement.GetProperty("output_config").GetProperty("format");
        await Assert.That(format.TryGetProperty("name", out _)).IsFalse();
        await Assert.That(format.GetProperty("type").GetString()).IsEqualTo("json_schema");
        await Assert.That(format.TryGetProperty("schema", out _)).IsTrue();
        await Assert.That(probe.Effects.Contains("messages.output_format_reduced")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StrictLegacyFormatOnNonNativeModelGetsFormat400(CancellationToken ct)
    {
        byte[] body = Encoding.UTF8.GetBytes("""{"model":"claude-sonnet-4.5","max_tokens":100,"output_format":{"type":"json_schema","schema":{},"strict":true},"messages":[{"role":"user","content":"hi"}]}""");
        AnthropicMessagesValidationResult result = AnthropicMessagesRequestValidator.Validate(body, "application/json");
        await Assert.That(result.Error).IsNull();
        ModelResolver resolver = await CreateResolverAsync();
        ModelResolutionResult resolution = resolver.Resolve(result.Facts!.Model, ModelResolutionScope.Messages);
        WireSelection decision = WireSelector.Select(
            Ghcp.Kernel.Wire.ClientProtocol.AnthropicMessages,
            result.Facts.GenericFacts,
            new ModelProfile(resolution.Model, resolution.Reason));
        await Assert.That(decision.Rejection).IsNotNull();
        await Assert.That(decision.Rejection!.HttpStatus).IsEqualTo(400);
        await Assert.That(decision.Rejection.Param).IsEqualTo("output_config.format");
        await Assert.That(decision.Rejection.Code).IsEqualTo("unsupported_output_config_format");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LegacyFormatSurvivesDerivedThinkingEffort(CancellationToken ct)
    {
        LegacyProbe probe = await RunAsync("""{"model":"claude-opus-5.5","max_tokens":100,"thinking":{"type":"enabled","budget_tokens":30000},"output_format":{"type":"json_schema","schema":{}},"messages":[{"role":"user","content":"hi"}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Dom);
        JsonElement config = body.RootElement.GetProperty("output_config");
        await Assert.That(config.GetProperty("effort").GetString()).IsEqualTo("high");
        await Assert.That(config.GetProperty("format").GetProperty("type").GetString()).IsEqualTo("json_schema");
        await Assert.That(body.RootElement.GetProperty("thinking").GetProperty("type").GetString()).IsEqualTo("adaptive");
        await Assert.That(body.RootElement.TryGetProperty("output_format", out _)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LegacyNullLeavesExistingOutputConfigUntouched(CancellationToken ct)
    {
        LegacyProbe probe = await RunAsync("""{"model":"claude-opus-5.5","max_tokens":100,"output_format":null,"output_config":{"effort":"medium"},"messages":[{"role":"user","content":"hi"}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Dom);
        await Assert.That(body.RootElement.TryGetProperty("output_format", out _)).IsFalse();
        await Assert.That(body.RootElement.GetProperty("output_config").GetProperty("effort").GetString()).IsEqualTo("medium");
    }

    [Test, Timeout(10_000)]
    public async Task StreamingAndDomLegacyUpgradeAgree(CancellationToken ct)
    {
        LegacyProbe probe = await RunAsync("""{"model":"claude-opus-5.5","max_tokens":100,"output_format":{"type":"json_schema","schema":{"a":1}},"output_config":{"effort":"low"},"messages":[{"role":"user","content":"hi"}]}""");
        using JsonDocument dom = JsonDocument.Parse(probe.Dom);
        using JsonDocument stream = JsonDocument.Parse(probe.Stream);
        await Assert.That(FixtureJson.CanonicalEqual(dom.RootElement, stream.RootElement)).IsTrue()
            .Because($"dom {probe.Dom} stream {probe.Stream}");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private sealed record LegacyProbe(string Dom, string Stream, IReadOnlyList<string> Effects);

    private static async Task<LegacyProbe> RunAsync(string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(body, "application/json");
        await Assert.That(validation.Error).IsNull().Because(json);
        AnthropicMessagesRequestFacts facts = validation.Facts!;
        ModelResolver resolver = await CreateResolverAsync();
        ModelResolutionResult resolution = resolver.Resolve(facts.Model, ModelResolutionScope.Messages);
        CopilotMessagesPatchPlan plan = CopilotMessagesPatchPlan.Build(
            facts,
            resolution,
            new ModelProfile(resolution.Model),
            new CopilotRequestContext(),
            anthropicBetaHeader: null);
        using var buffer = new JsonRewriteBuffer(body.Length + 64);
        JsonRewriteResult streaming = JsonStreamRewriter.RewriteInto(body, plan.RequestOps, facts.GenericFacts, headers: null, buffer);
        JsonRewriteResult dom = JsonStreamRewriter.RewriteDocument(JsonRewriteParser.Parse(body, rejectDuplicateKeys: true).Root!, body, facts.HadBom, plan.RequestOps, facts.GenericFacts);
        return new LegacyProbe(
            Encoding.UTF8.GetString(dom.Body.Span),
            Encoding.UTF8.GetString(streaming.Body.Span),
            plan.Effects);
    }

    private static async Task<ModelResolver> CreateResolverAsync()
    {
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(CatalogJson, Encoding.UTF8, "application/json"),
        });
        var catalog = new ModelCatalog(new UpstreamDispatcher(new CatalogHttpClientFactory(handler), CopilotHeaders.FallbackEditorVersion), new CatalogBearerSource());
        await catalog.InitializeAsync(CancellationToken.None);
        return new ModelResolver(CodecRuntimeFixture.Accessor(catalog));
    }
}
