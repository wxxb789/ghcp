using System.Text.Json;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class ResponsesCompactionTests
{
    private static async Task<(
        CopilotResponsesPatchPlan Plan,
        JsonElement Body)> AssertCaseAsync(string caseName, CancellationToken ct)
    {
        JsonElement root = RequestPolicyFixture.Read("compaction.cases.json");
        JsonElement fixtureCase = root.GetProperty("cases").GetProperty(caseName);
        JsonElement body = fixtureCase.GetProperty("body");
        JsonElement expected = fixtureCase.GetProperty("expected");
        RequestPolicyOptions policies = RequestPolicyFixture.Policies(fixtureCase);
        (_, CopilotResponsesPatchPlan plan, string rewritten) = await RequestPolicyFixture.PlanPassthroughAsync(
            body,
            body.GetProperty("model").GetString()!,
            root.GetProperty("catalog"),
            policies,
            ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement actualInput = document.RootElement.GetProperty("input");
        await Assert.That(FixtureJson.CanonicalEqual(actualInput, expected.GetProperty("input")))
            .IsTrue()
            .Because($"{caseName}: actual {actualInput.GetRawText()}");
        string[] expectedEffects = [.. expected.GetProperty("effects").EnumerateArray()
            .Select(static item => item.GetString()!)];
        await Assert.That(plan.Effects.SequenceEqual(expectedEffects)).IsTrue()
            .Because($"{caseName}: [{string.Join(", ", plan.Effects)}]");
        return (plan, document.RootElement.Clone());
    }

    private static bool HasCompactionOp(CopilotResponsesPatchPlan plan) =>
        plan.RequestOps.Any(static op =>
            op.Kind == JsonRewriteOpKind.RemoveArrayElementsWhere
            && op.Predicate == JsonPatchPredicate.ResponsesBeforeLatestCompaction);

    [Test, Timeout(10_000)]
    public async Task DisabledLeavesInput(CancellationToken ct)
    {
        (CopilotResponsesPatchPlan plan, _) = await AssertCaseAsync("disabled-leaves-input", ct);
        await Assert.That(HasCompactionOp(plan)).IsFalse();
        JsonElement messagesBody = JsonElement.Parse(
            """
            {"model":"gpt-4.1","max_tokens":16,"messages":[
              {"role":"user","content":"pre"},
              {"role":"assistant","content":[
                {"type":"text","text":"post"},
                {"type":"thinking","thinking":"x","signature":"cm1#cipher@c1"}]}
            ]}
            """);
        JsonElement root = RequestPolicyFixture.Read("compaction.cases.json");
        (_, CopilotResponsesPatchPlan translatedPlan, string translated) =
            await RequestPolicyFixture.PlanTranslatedAsync(
                messagesBody,
                "gpt-4.1",
                root.GetProperty("catalog"),
                RequestPolicyOptions.Default,
                ct);
        await Assert.That(translatedPlan.Effects.SequenceEqual(["responses.phase_filtered:1"]))
            .IsTrue()
            .Because($"[{string.Join(", ", translatedPlan.Effects)}]");
        await Assert.That(translated.Contains("\"phase\"", StringComparison.Ordinal)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DropsItemsBeforeLatestCompaction(CancellationToken ct)
    {
        (CopilotResponsesPatchPlan plan, _) = await AssertCaseAsync("drops-before-latest", ct);
        await Assert.That(HasCompactionOp(plan)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LatestOfSeveralCompactionsWins(CancellationToken ct)
    {
        await AssertCaseAsync("latest-of-several-wins", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task IndexIsComputedAfterMarkerRemoval(CancellationToken ct)
    {
        (CopilotResponsesPatchPlan plan, _) = await AssertCaseAsync("index-after-marker-removal", ct);
        await Assert.That(HasCompactionOp(plan)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task IndexIsComputedAfterUnresolvableFilter(CancellationToken ct)
    {
        (CopilotResponsesPatchPlan plan, _) = await AssertCaseAsync("index-after-unresolvable-filter", ct);
        await Assert.That(HasCompactionOp(plan)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CompactionFirstProducesNoOpOrEffect(CancellationToken ct)
    {
        (CopilotResponsesPatchPlan plan, _) = await AssertCaseAsync("compaction-first-no-op", ct);
        await Assert.That(HasCompactionOp(plan)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NoCompactionProducesNoOpOrEffect(CancellationToken ct)
    {
        (CopilotResponsesPatchPlan plan, _) = await AssertCaseAsync("no-compaction-no-op", ct);
        await Assert.That(HasCompactionOp(plan)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EffectCountAndPhaseEffectCountSurvivorsOnly(CancellationToken ct)
    {
        (CopilotResponsesPatchPlan plan, _) = await AssertCaseAsync("effect-count-and-phase-survivors", ct);
        await Assert.That(plan.Headers.ContainsKey("copilot-vision-request")).IsFalse()
            .Because("a pre-compaction image must not set the vision header");
        JsonElement messagesBody = JsonElement.Parse(
            """
            {"model":"gpt-4.1","max_tokens":16,"messages":[
              {"role":"user","content":[
                {"type":"image","source":{"type":"base64","media_type":"image/png","data":"aGk="}}]},
              {"role":"assistant","content":[
                {"type":"thinking","thinking":"x","signature":"cm1#cipher@c1"},
                {"type":"text","text":"post"}]}
            ]}
            """);
        JsonElement root = RequestPolicyFixture.Read("compaction.cases.json");
        (_, CopilotResponsesPatchPlan translatedPlan, _) =
            await RequestPolicyFixture.PlanTranslatedAsync(
                messagesBody,
                "gpt-4.1",
                root.GetProperty("catalog"),
                new RequestPolicyOptions { ResponsesApiAutoCompactInput = true },
                ct);
        await Assert.That(translatedPlan.Headers.ContainsKey("copilot-vision-request")).IsFalse()
            .Because("a pre-compaction translated image must not set the vision header");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
