using System.Text.Json;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class ResponsesParameterFilterPolicyTests
{
    private static async Task<(
        CopilotResponsesPatchPlan Plan,
        JsonElement Body)> RunPassthroughAsync(string caseName, CancellationToken ct)
    {
        JsonElement root = RequestPolicyFixture.Read("parameter-filters.cases.json");
        JsonElement fixtureCase = root.GetProperty("cases").GetProperty(caseName);
        JsonElement body = fixtureCase.GetProperty("body");
        RequestPolicyOptions policies = RequestPolicyFixture.Policies(fixtureCase);
        bool inputTokens = fixtureCase.TryGetProperty("inputTokens", out JsonElement tokens)
            && tokens.GetBoolean();
        (_, CopilotResponsesPatchPlan plan, string rewritten) = inputTokens
            ? await RequestPolicyFixture.PlanInputTokensAsync(body, ct)
            : await RequestPolicyFixture.PlanPassthroughAsync(
                body,
                body.GetProperty("model").GetString()!,
                root.GetProperty("catalog"),
                policies,
                ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        return (plan, document.RootElement.Clone());
    }

    private static async Task AssertPassthroughCaseAsync(string caseName, CancellationToken ct)
    {
        JsonElement fixtureCase = RequestPolicyFixture.Read("parameter-filters.cases.json")
            .GetProperty("cases").GetProperty(caseName);
        JsonElement expected = fixtureCase.GetProperty("expected");
        (CopilotResponsesPatchPlan plan, JsonElement body) = await RunPassthroughAsync(caseName, ct);
        await Assert.That(FixtureJson.CanonicalEqual(body, expected.GetProperty("body")))
            .IsTrue()
            .Because($"{caseName}: actual {body.GetRawText()}");
        string[] expectedEffects = [.. expected.GetProperty("effects").EnumerateArray()
            .Select(static item => item.GetString()!)];
        await Assert.That(plan.Effects.SequenceEqual(expectedEffects)).IsTrue()
            .Because($"{caseName}: [{string.Join(", ", plan.Effects)}]");
    }

    [Test, Timeout(10_000)]
    public async Task DefaultNoStripForNonReasoningModel(CancellationToken ct)
    {
        await AssertPassthroughCaseAsync("non-reasoning-default", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DefaultStripsTemperatureAndTopPForReasoningModel(CancellationToken ct)
    {
        await AssertPassthroughCaseAsync("reasoning-default", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OnlyPresentKeysRemovedAndCounted(CancellationToken ct)
    {
        await AssertPassthroughCaseAsync("only-present-keys", ct);
        await AssertPassthroughCaseAsync("literal-root-names", ct);
        await AssertPassthroughCaseAsync("post-op-root-presence", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ReplaceDefaultDisablesDefaultWithoutRules(CancellationToken ct)
    {
        await AssertPassthroughCaseAsync("replace-default-disables", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UserGlobRuleStripsParams(CancellationToken ct)
    {
        await AssertPassthroughCaseAsync("user-glob", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AllMatchingRulesUnion(CancellationToken ct)
    {
        await AssertPassthroughCaseAsync("all-matching-rules", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OverlappingParamsDedupeAndCountOnce(CancellationToken ct)
    {
        await AssertPassthroughCaseAsync("overlapping-dedupe", ct);
        (CopilotResponsesPatchPlan plan, _) = await RunPassthroughAsync("overlapping-dedupe", ct);
        await Assert.That(plan.RequestOps.Count(static op =>
            op.Kind == JsonRewriteOpKind.RemoveAtPath && op.Path.Text == "temperature")).IsEqualTo(1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CodexReasoningModelStillStripsTopP(CancellationToken ct)
    {
        await AssertPassthroughCaseAsync("codex-no-exemption", ct);
        (_, JsonElement body) = await RunPassthroughAsync("codex-no-exemption", ct);
        await Assert.That(body.TryGetProperty("top_p", out _)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OrderContextManagementThenFiltersThenOutputFloor(CancellationToken ct)
    {
        await AssertPassthroughCaseAsync("order-context-filters-floor", ct);
        (CopilotResponsesPatchPlan plan, _) = await RunPassthroughAsync("order-context-filters-floor", ct);
        List<JsonRewriteOp> ops = [.. plan.RequestOps];
        int injected = ops.FindIndex(static op =>
            op.Kind == JsonRewriteOpKind.SetAtPath && op.Path.Text == "context_management");
        int filter = ops.FindIndex(static op =>
            op.Kind == JsonRewriteOpKind.RemoveAtPath && op.Path.Text == "temperature");
        int floor = ops.FindIndex(static op =>
            op.Kind == JsonRewriteOpKind.ClampNumber && op.Path.Text == "max_output_tokens");
        await Assert.That(injected).IsGreaterThanOrEqualTo(0);
        await Assert.That(filter).IsGreaterThan(injected);
        await Assert.That(floor).IsGreaterThan(filter);
        await AssertPassthroughCaseAsync("reasoning-resurrection", ct);
        (CopilotResponsesPatchPlan resumed, _) = await RunPassthroughAsync("reasoning-resurrection", ct);
        await Assert.That(resumed.RequestOps.Any(static op =>
            op.Kind == JsonRewriteOpKind.SetAtPath && op.Path.Text == "reasoning.effort")).IsFalse();
        await Assert.That(resumed.RequestOps.Any(static op =>
            op.Kind == JsonRewriteOpKind.ClampNumber && op.Path.Text == "max_output_tokens")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TranslatedPathUsesRootKeyPresence(CancellationToken ct)
    {
        JsonElement root = RequestPolicyFixture.Read("parameter-filters.cases.json");
        JsonElement fixtureCase = root.GetProperty("cases").GetProperty("translated-root-keys");
        JsonElement expected = fixtureCase.GetProperty("expected");
        RequestPolicyOptions policies = RequestPolicyFixture.Policies(fixtureCase);
        (_, CopilotResponsesPatchPlan plan, string rewritten) = await RequestPolicyFixture.PlanTranslatedAsync(
            fixtureCase.GetProperty("messagesBody"),
            fixtureCase.GetProperty("model").GetString()!,
            root.GetProperty("catalog"),
            policies,
            ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        foreach (JsonElement absent in expected.GetProperty("absent").EnumerateArray())
        {
            string name = absent.GetString()!;
            await Assert.That(document.RootElement.TryGetProperty(name, out _)).IsFalse().Because(name);
        }

        string[] expectedEffects = [.. expected.GetProperty("effects").EnumerateArray()
            .Select(static item => item.GetString()!)];
        await Assert.That(plan.Effects.SequenceEqual(expectedEffects)).IsTrue()
            .Because($"[{string.Join(", ", plan.Effects)}]");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BuildInputTokensAppliesNoneOfThePolicies(CancellationToken ct)
    {
        await AssertPassthroughCaseAsync("build-input-tokens", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
