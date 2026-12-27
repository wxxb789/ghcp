using System.Text.Json;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class ModelReasoningEffortPolicyTests
{
    private static async Task<(JsonElement Body, List<string> Effects)> RunAsync(
        string caseName,
        CancellationToken ct)
    {
        JsonElement root = RequestPolicyFixture.Read("reasoning-effort.cases.json");
        JsonElement fixtureCase = root.GetProperty("cases").GetProperty(caseName);
        string model = fixtureCase.GetProperty("model").GetString()!;
        JsonElement reasoning = fixtureCase.GetProperty("reasoning");
        ConversationReasoningMode mode = reasoning.GetProperty("mode").GetString() switch
        {
            "enabled" => ConversationReasoningMode.Enabled,
            "disabled" => ConversationReasoningMode.Disabled,
            "adaptive" => ConversationReasoningMode.Adaptive,
            _ => ConversationReasoningMode.Unspecified,
        };
        ConversationText? effort = reasoning.TryGetProperty("effort", out JsonElement effortElement)
            ? ConversationText.FromOwned(effortElement.GetString()!)
            : null;
        var request = new ConversationRequest(model, model)
        {
            Reasoning = new ConversationReasoning(mode, Effort: effort),
        };
        ModelProfile profile = await RequestPolicyFixture.ProfileAsync(root.GetProperty("catalog"), model, ct);
        RequestPolicyOptions policies = RequestPolicyFixture.Policies(fixtureCase);
        CopilotResponsesEncodedRequest encoded = CopilotResponsesRequestEncoder.Encode(request, profile, policies);
        using JsonDocument document = JsonDocument.Parse(encoded.Body);
        return (document.RootElement.Clone(), [.. encoded.Effects]);
    }

    private static async Task AssertCaseAsync(string caseName, CancellationToken ct)
    {
        JsonElement expected = RequestPolicyFixture.Read("reasoning-effort.cases.json")
            .GetProperty("cases").GetProperty(caseName).GetProperty("expected");
        (JsonElement body, List<string> effects) = await RunAsync(caseName, ct);
        await Assert.That(body.TryGetProperty("reasoning", out JsonElement reasoning)).IsTrue().Because(caseName);
        await Assert.That(FixtureJson.CanonicalEqual(reasoning, expected.GetProperty("reasoning")))
            .IsTrue()
            .Because($"{caseName}: actual {reasoning.GetRawText()}");
        string[] expectedEffects = [.. expected.GetProperty("effects").EnumerateArray()
            .Select(static item => item.GetString()!)];
        await Assert.That(effects.SequenceEqual(expectedEffects)).IsTrue()
            .Because($"{caseName}: [{string.Join(", ", effects)}]");
    }

    [Test, Timeout(10_000)]
    public async Task EnabledWithoutConfigDefaultsHigh(CancellationToken ct)
    {
        await AssertCaseAsync("enabled-default", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EnabledUsesConfiguredEffort(CancellationToken ct)
    {
        await AssertCaseAsync("enabled-configured", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EnabledIgnoresConfigKeyedByAnotherModel(CancellationToken ct)
    {
        await AssertCaseAsync("enabled-other-model", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AdaptiveStaysMediumDespiteConfig(CancellationToken ct)
    {
        await AssertCaseAsync("adaptive-configured", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ExplicitEffortWinsOverConfig(CancellationToken ct)
    {
        await AssertCaseAsync("explicit-wins", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DisabledProducesNoneWithLossyEffort(CancellationToken ct)
    {
        await AssertCaseAsync("disabled-lossy", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ClampConfiguredEffortToAdvertised(CancellationToken ct)
    {
        await AssertCaseAsync("clamp-configured", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ClampConfiguredAboveAdvertisedMax(CancellationToken ct)
    {
        await AssertCaseAsync("clamp-above-advertised-max", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NoAdvertisedListPassesThrough(CancellationToken ct)
    {
        await AssertCaseAsync("no-advertised-passthrough", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
