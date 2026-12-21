using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class ResponsesEffortClampTests
{
    private static async Task<(string Rewritten, ResponsesTestKit.PlanResult Result)> RunAsync(
        string model,
        string effort,
        string? catalog = null,
        CancellationToken ct = default)
    {
        string effortJson = effort == "null" ? "null" : "\"" + effort + "\"";
        string body = "{\"model\":\"" + model + "\",\"input\":\"hi\",\"reasoning\":{\"effort\":" + effortJson + "}}";
        ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(
            body,
            model,
            true,
            null,
            ct,
            catalog ?? ResponsesTestKit.StandardCatalog);
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(
            body,
            model,
            true,
            null,
            ct,
            catalog ?? ResponsesTestKit.StandardCatalog);
        return (rewritten, result);
    }

    private static string? Effort(string rewritten)
    {
        using JsonDocument document = JsonDocument.Parse(rewritten);
        return document.RootElement.GetProperty("reasoning").GetProperty("effort").GetString();
    }

    [Test, Timeout(10_000)]
    public async Task RankedUnadvertisedClampsToHighestAdvertised(CancellationToken ct)
    {
        (string rewritten, ResponsesTestKit.PlanResult result) = await RunAsync("reasoner-a", "max", ct: ct);
        await Assert.That(Effort(rewritten)).IsEqualTo("high");
        await Assert.That(result.Plan.Effects.Contains("responses.reasoning_effort_lowered")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task XhighClampsToHighestEvenWhenSparseListSkipsRungs(CancellationToken ct)
    {
        const string catalog = """{"data":[{"id":"sparse","supported_endpoints":["/responses"],"capabilities":{"supports":{"reasoning_effort":["max","low"]},"limits":{}}}]}""";
        (string rewritten, ResponsesTestKit.PlanResult result) = await RunAsync("sparse", "xhigh", catalog, ct);
        await Assert.That(Effort(rewritten)).IsEqualTo("max");
        await Assert.That(result.Plan.Effects.Contains("responses.reasoning_effort_lowered")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AdvertisedRankedEffortPassesUnchanged(CancellationToken ct)
    {
        (string rewritten, ResponsesTestKit.PlanResult result) = await RunAsync("reasoner-a", "low", ct: ct);
        await Assert.That(Effort(rewritten)).IsEqualTo("low");
        await Assert.That(result.Plan.Effects.Contains("responses.reasoning_effort_lowered")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GrokNoneRewritesToLowestAdvertisedRank(CancellationToken ct)
    {
        const string catalog = """{"data":[{"id":"grok-4.5","supported_endpoints":["/responses"],"capabilities":{"supports":{"reasoning_effort":["medium","high","low"]},"limits":{}}}]}""";
        (string rewritten, ResponsesTestKit.PlanResult result) = await RunAsync("grok-4.5", "none", catalog, ct);
        await Assert.That(Effort(rewritten)).IsEqualTo("low");
        await Assert.That(result.Plan.Effects.Contains("responses.reasoning_effort_lowered")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GrokMinimalPassesThroughUnchanged(CancellationToken ct)
    {
        (string rewritten, ResponsesTestKit.PlanResult result) = await RunAsync("grok-4.5", "minimal", ct: ct);
        await Assert.That(Effort(rewritten)).IsEqualTo("minimal");
        await Assert.That(result.Plan.Effects.Contains("responses.reasoning_effort_lowered")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonGrokNoneAndMinimalPassThroughUnchanged(CancellationToken ct)
    {
        foreach (string effort in new[] { "none", "minimal" })
        {
            (string rewritten, ResponsesTestKit.PlanResult result) = await RunAsync("reasoner-a", effort, ct: ct);
            await Assert.That(Effort(rewritten)).IsEqualTo(effort).Because(effort);
            await Assert.That(result.Plan.Effects.Contains("responses.reasoning_effort_lowered")).IsFalse().Because(effort);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NoAdvertisedEffortLeavesValueUnchanged(CancellationToken ct)
    {
        const string catalog = """{"data":[{"id":"plain","supported_endpoints":["/responses"],"capabilities":{"supports":{},"limits":{}}}]}""";
        (string rewritten, ResponsesTestKit.PlanResult result) = await RunAsync("plain", "high", catalog, ct);
        await Assert.That(Effort(rewritten)).IsEqualTo("high");
        await Assert.That(result.Plan.Effects.Contains("responses.reasoning_effort_lowered")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NullEffortIsUntouchedAndSummarySurvives(CancellationToken ct)
    {
        const string body = """{"model":"reasoner-a","input":"hi","reasoning":{"effort":null,"summary":"auto"}}""";
        ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(body, "reasoner-a", true, null, ct);
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "reasoner-a", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        await Assert.That(document.RootElement.GetProperty("reasoning").GetProperty("effort").ValueKind).IsEqualTo(JsonValueKind.Null);
        await Assert.That(document.RootElement.GetProperty("reasoning").GetProperty("summary").GetString()).IsEqualTo("auto");
        await Assert.That(result.Plan.Effects.Contains("responses.reasoning_effort_lowered")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GrokNonePassesWhenNoneIsAdvertised(CancellationToken ct)
    {
        const string catalog = """{"data":[{"id":"grok-4.5","supported_endpoints":["/responses"],"capabilities":{"supports":{"reasoning_effort":["none","low"]},"limits":{}}}]}""";
        (string rewritten, ResponsesTestKit.PlanResult result) = await RunAsync("grok-4.5", "none", catalog, ct);
        await Assert.That(Effort(rewritten)).IsEqualTo("none");
        await Assert.That(result.Plan.Effects.Contains("responses.reasoning_effort_lowered")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GrokNoneWithoutRankedTargetLeavesValueUnchanged(CancellationToken ct)
    {
        const string catalog = """{"data":[{"id":"grok-4.5","supported_endpoints":["/responses"],"capabilities":{"supports":{"reasoning_effort":["none"]},"limits":{}}}]}""";
        (string rewritten, ResponsesTestKit.PlanResult result) = await RunAsync("grok-4.5", "none", catalog, ct);
        await Assert.That(Effort(rewritten)).IsEqualTo("none");
        await Assert.That(result.Plan.Effects.Contains("responses.reasoning_effort_lowered")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
