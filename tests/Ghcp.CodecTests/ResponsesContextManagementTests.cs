using System.Text.Json;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class ResponsesContextManagementTests
{
    private static async Task<(
        CopilotResponsesPatchPlan Plan,
        JsonElement Body)> AssertCaseAsync(string caseName, CancellationToken ct)
    {
        JsonElement root = RequestPolicyFixture.Read("context-management.cases.json");
        JsonElement fixtureCase = root.GetProperty("cases").GetProperty(caseName);
        JsonElement expected = fixtureCase.GetProperty("expected");
        RequestPolicyOptions policies = RequestPolicyFixture.Policies(fixtureCase);
        CopilotResponsesPatchPlan plan;
        string rewritten;
        if (fixtureCase.TryGetProperty("messagesBody", out JsonElement messagesBody))
        {
            string model = fixtureCase.GetProperty("model").GetString()!;
            (_, plan, rewritten) = await RequestPolicyFixture.PlanTranslatedAsync(
                messagesBody,
                model,
                root.GetProperty("catalog"),
                policies,
                ct);
        }
        else
        {
            JsonElement body = fixtureCase.GetProperty("body");
            (_, plan, rewritten) = await RequestPolicyFixture.PlanPassthroughAsync(
                body,
                body.GetProperty("model").GetString()!,
                root.GetProperty("catalog"),
                policies,
                ct);
        }

        using JsonDocument document = JsonDocument.Parse(rewritten);
        bool present = document.RootElement.TryGetProperty("context_management", out JsonElement actual);
        if (!expected.TryGetProperty("context_management", out JsonElement expectedContext))
        {
            await Assert.That(present).IsFalse().Because($"{caseName}: {document.RootElement.GetRawText()}");
        }
        else
        {
            await Assert.That(present).IsTrue().Because(caseName);
            await Assert.That(FixtureJson.CanonicalEqual(actual, expectedContext))
                .IsTrue()
                .Because($"{caseName}: actual {actual.GetRawText()}");
        }

        string[] expectedEffects = [.. expected.GetProperty("effects").EnumerateArray()
            .Select(static item => item.GetString()!)];
        await Assert.That(plan.Effects.SequenceEqual(expectedEffects)).IsTrue()
            .Because($"{caseName}: [{string.Join(", ", plan.Effects)}]");
        return (plan, document.RootElement.Clone());
    }

    [Test, Timeout(10_000)]
    public async Task DisabledDoesNotInject(CancellationToken ct)
    {
        await AssertCaseAsync("disabled-no-inject", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DefaultThresholdIs50000(CancellationToken ct)
    {
        (_, JsonElement body) = await AssertCaseAsync("enabled-listed-default", ct);
        await Assert.That(body.GetProperty("context_management")[0].GetProperty("compact_threshold").GetInt64())
            .IsEqualTo(50_000);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MaxPromptTokensFloor(CancellationToken ct)
    {
        await AssertCaseAsync("max-prompt-tokens-floor", ct);
        await AssertCaseAsync("max-prompt-tokens-floor-zero", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ModelNotListedDoesNotInject(CancellationToken ct)
    {
        await AssertCaseAsync("not-listed", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ExactMatchGlobDoesNotMatch(CancellationToken ct)
    {
        await AssertCaseAsync("glob-not-match", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ExistingContextManagementPreserved(CancellationToken ct)
    {
        await AssertCaseAsync("existing-null", ct);
        await AssertCaseAsync("existing-value", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EffectRecordedOnce(CancellationToken ct)
    {
        (CopilotResponsesPatchPlan plan, _) = await AssertCaseAsync("effect-once", ct);
        await Assert.That(plan.Effects.Count(static effect => effect == "responses.context_management"))
            .IsEqualTo(1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TranslatedPathInjects(CancellationToken ct)
    {
        await AssertCaseAsync("translated-inject", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ContextManagementRunsBeforeParameterFiltersAndCanBeStripped(CancellationToken ct)
    {
        (CopilotResponsesPatchPlan plan, _) = await AssertCaseAsync("ordering-strip", ct);
        int injected = plan.RequestOps.ToList().FindIndex(static op =>
            op.Kind == JsonRewriteOpKind.SetAtPath && op.Path.Text == "context_management");
        int removed = plan.RequestOps.ToList().FindIndex(static op =>
            op.Kind == JsonRewriteOpKind.RemoveAtPath && op.Path.Text == "context_management");
        await Assert.That(injected).IsGreaterThanOrEqualTo(0);
        await Assert.That(removed).IsGreaterThan(injected);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
