using System.Text.Json;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

public sealed class ResponsesLegacyUpgradeTests
{
    [Test, Timeout(10_000)]
    public async Task GenerateSummaryAloneUpgradesToSummary(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","reasoning":{"generate_summary":"concise"}}""";
        ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(body, "gpt-4.1", true, null, ct);
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement reasoning = document.RootElement.GetProperty("reasoning");
        await Assert.That(reasoning.TryGetProperty("generate_summary", out _)).IsFalse();
        await Assert.That(reasoning.GetProperty("summary").GetString()).IsEqualTo("concise");
        await Assert.That(result.Plan.Effects.Contains("deprecated_field_upgraded:reasoning.generate_summary")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CurrentSummaryWinsAndLegacyIsRemoved(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","reasoning":{"generate_summary":"detailed","summary":"auto"}}""";
        ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(body, "gpt-4.1", true, null, ct);
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement reasoning = document.RootElement.GetProperty("reasoning");
        await Assert.That(reasoning.TryGetProperty("generate_summary", out _)).IsFalse();
        await Assert.That(reasoning.GetProperty("summary").GetString()).IsEqualTo("auto");
        await Assert.That(result.Plan.Effects.Contains("deprecated_field_upgraded:reasoning.generate_summary")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NullGenerateSummaryUpgradesToNullSummary(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","reasoning":{"generate_summary":null}}""";
        ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(body, "gpt-4.1", true, null, ct);
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement reasoning = document.RootElement.GetProperty("reasoning");
        await Assert.That(reasoning.TryGetProperty("generate_summary", out _)).IsFalse();
        await Assert.That(reasoning.GetProperty("summary").ValueKind).IsEqualTo(JsonValueKind.Null);
        await Assert.That(result.Plan.Effects.Contains("deprecated_field_upgraded:reasoning.generate_summary")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NullCurrentSummaryDoesNotWin(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","reasoning":{"generate_summary":"concise","summary":null}}""";
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement reasoning = document.RootElement.GetProperty("reasoning");
        await Assert.That(reasoning.TryGetProperty("generate_summary", out _)).IsFalse();
        await Assert.That(reasoning.GetProperty("summary").GetString()).IsEqualTo("concise");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task PromptCacheRetentionIsDroppedAndCounted(CancellationToken ct)
    {
        foreach (string value in new[] { "\"24h\"", "null" })
        {
            string body = """{"model":"gpt-4.1","input":"hi","prompt_cache_retention":""" + value + "}";
            ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(body, "gpt-4.1", true, null, ct);
            string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
            using JsonDocument document = JsonDocument.Parse(rewritten);
            await Assert.That(document.RootElement.TryGetProperty("prompt_cache_retention", out _)).IsFalse().Because(value);
            await Assert.That(result.Plan.Effects.Contains("lossy_field_ignored:prompt_cache_retention")).IsTrue().Because(value);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonNullPromptIsRejectedWith400BeforeDispatch(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","prompt":{"id":"p"}}""";
        ProxyErrorException? caught = null;
        try
        {
            _ = await ResponsesTestKit.CreatePlanAsync(body, "gpt-4.1", true, null, ct);
        }
        catch (ProxyErrorException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(caught!.Error.HttpStatus).IsEqualTo(400);
        await Assert.That(caught.Error.Param).IsEqualTo("prompt");
        await Assert.That(caught.Error.Kind).IsEqualTo(ProxyErrorKind.InvalidRequest);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NullPromptIsRemovedWithoutRejectionOrEffect(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","prompt":null}""";
        ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(body, "gpt-4.1", true, null, ct);
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        await Assert.That(document.RootElement.TryGetProperty("prompt", out _)).IsFalse();
        await Assert.That(result.Plan.Effects.Any(static effect => effect.Contains("prompt", StringComparison.Ordinal))).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task McpConnectorIdIsRejectedWithToolPathParam(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","tools":[{"type":"web_search"},{"type":"mcp","server_label":"m","connector_id":"c"}]}""";
        ProxyErrorException? caught = null;
        try
        {
            _ = await ResponsesTestKit.CreatePlanAsync(body, "gpt-4.1", true, null, ct);
        }
        catch (ProxyErrorException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(caught!.Error.HttpStatus).IsEqualTo(400);
        await Assert.That(caught.Error.Param).IsEqualTo("tools[1].connector_id");
        await Assert.That(caught.Error.Message).Contains("connector_id", StringComparison.Ordinal);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task McpConnectorIdNullIsAlsoRejected(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","tools":[{"type":"mcp","server_label":"m","connector_id":null}]}""";
        ProxyErrorException? caught = null;
        try
        {
            _ = await ResponsesTestKit.CreatePlanAsync(body, "gpt-4.1", true, null, ct);
        }
        catch (ProxyErrorException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(caught!.Error.Param).IsEqualTo("tools[0].connector_id");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task McpWithServerUrlIsForwardedUntouched(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","tools":[{"type":"mcp","server_label":"m","server_url":"https://mcp.example.test","allowed_tools":["a"]}]}""";
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument original = JsonDocument.Parse(body);
        using JsonDocument actual = JsonDocument.Parse(rewritten);
        await Assert.That(FixtureJson.CanonicalEqual(actual.RootElement.GetProperty("tools"), original.RootElement.GetProperty("tools"))).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MaxTokensIsForwardedAsUnknownKeyNotRenamed(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","max_tokens":123}""";
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        await Assert.That(document.RootElement.GetProperty("max_tokens").GetInt32()).IsEqualTo(123);
        await Assert.That(document.RootElement.TryGetProperty("max_completion_tokens", out _)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InputTokensPlanAppliesLegacyOpsMarkerStoreOnly(CancellationToken ct)
    {
        const string body = """
            {"model":"unknown","input":[{"type":"message","role":"user","content":"x __SUBAGENT_MARKER__{\"agent_id\":\"a\"}"}],"reasoning":{"generate_summary":"auto"},"prompt_cache_retention":"24h","store":true,"temperature":1,"max_output_tokens":1}
            """;
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(body);
        OpenAiResponsesValidationResult validation = OpenAiResponsesRequestValidator.Validate(
            bytes,
            "application/json",
            true,
            inputTokensMode: true);
        await Assert.That(validation.Error).IsNull();
        CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.BuildInputTokens(validation.Facts!);
        await Assert.That(plan.Effects.Contains("deprecated_field_upgraded:reasoning.generate_summary")).IsTrue();
        await Assert.That(plan.Effects.Contains("lossy_field_ignored:prompt_cache_retention")).IsTrue();
        await Assert.That(plan.Headers.Count).IsEqualTo(0);

        using var buffer = new Ghcp.Kernel.JsonRewrite.JsonRewriteBuffer(1024);
        Ghcp.Kernel.JsonRewrite.JsonRewriteResult rewritten = Ghcp.Kernel.JsonRewrite.JsonStreamRewriter.RewriteInto(
            bytes,
            plan.RequestOps,
            validation.Facts!.GenericFacts,
            headers: null,
            buffer);
        using JsonDocument document = JsonDocument.Parse(System.Text.Encoding.UTF8.GetString(rewritten.Body.Span));
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("store").GetBoolean()).IsFalse();
        await Assert.That(root.TryGetProperty("prompt_cache_retention", out _)).IsFalse();
        await Assert.That(root.GetProperty("reasoning").TryGetProperty("generate_summary", out _)).IsFalse();
        await Assert.That(root.GetProperty("reasoning").GetProperty("summary").GetString()).IsEqualTo("auto");
        await Assert.That(root.GetProperty("temperature").GetDouble()).IsEqualTo(1);
        await Assert.That(root.GetProperty("max_output_tokens").GetInt32()).IsEqualTo(1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
