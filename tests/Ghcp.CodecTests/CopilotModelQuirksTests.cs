using System.Text.Json;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;

namespace Ghcp.CodecTests;

public sealed class CopilotModelQuirksTests
{
    private static CopilotModel Model(
        string id,
        bool? structuredOutputs = null,
        bool? adaptiveThinking = null,
        List<string>? reasoningEffort = null) =>
        new()
        {
            Id = JsonElement.Parse("\"" + id + "\""),
            Capabilities = new CopilotModelCapabilities
            {
                Supports = new CopilotModelSupports
                {
                    StructuredOutputs = structuredOutputs,
                    AdaptiveThinking = adaptiveThinking,
                    ReasoningEffort = reasoningEffort,
                },
            },
        };

    [Test, Timeout(10_000)]
    public async Task RejectingOutputConfigSetIsExact(CancellationToken ct)
    {
        await Assert.That(string.Join(",", CopilotModelQuirks.RejectingOutputConfig.Order(StringComparer.Ordinal)))
            .IsEqualTo("claude-haiku-4.5,claude-sonnet-4.5");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BlockingStructuredOutputSetIsExact(CancellationToken ct)
    {
        await Assert.That(string.Join(",", CopilotModelQuirks.BlockingNativeStructuredOutput.Order(StringComparer.Ordinal)))
            .IsEqualTo("claude-opus-4.7,claude-sonnet-4.6");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownModelSupportsOutputConfig(CancellationToken ct)
    {
        await Assert.That(CopilotModelQuirks.SupportsOutputConfig(null)).IsTrue();
        await Assert.That(CopilotModelQuirks.SupportsOutputConfig(Model("unknown-model"))).IsTrue();
        await Assert.That(CopilotModelQuirks.SupportsOutputConfig(Model("claude-opus-5.5"))).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RejectingModelsDoNotSupportOutputConfig(CancellationToken ct)
    {
        await Assert.That(CopilotModelQuirks.SupportsOutputConfig(Model("claude-sonnet-4.5"))).IsFalse();
        await Assert.That(CopilotModelQuirks.SupportsOutputConfig(Model("claude-haiku-4.5"))).IsFalse();
        await Assert.That(CopilotModelQuirks.SupportsOutputConfig(Model("claude-sonnet-4.6"))).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SupportsStructuredOutputsFalseWhenAbsentOrNullModel(CancellationToken ct)
    {
        await Assert.That(CopilotModelQuirks.SupportsStructuredOutputs(null)).IsFalse();
        await Assert.That(CopilotModelQuirks.SupportsStructuredOutputs(Model("m"))).IsFalse();
        await Assert.That(CopilotModelQuirks.SupportsStructuredOutputs(Model("m", structuredOutputs: false))).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SupportsStructuredOutputsTrueWhenAdvertised(CancellationToken ct)
    {
        await Assert.That(CopilotModelQuirks.SupportsStructuredOutputs(Model("claude-opus-5.5", structuredOutputs: true))).IsTrue();
        await Assert.That(CopilotModelQuirks.SupportsStructuredOutputs(Model("claude-sonnet-4.5", structuredOutputs: true))).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BlockingModelsDoNotSupportStructuredOutputsEvenWhenAdvertised(CancellationToken ct)
    {
        await Assert.That(CopilotModelQuirks.SupportsStructuredOutputs(Model("claude-opus-4.7", structuredOutputs: true))).IsFalse();
        await Assert.That(CopilotModelQuirks.SupportsStructuredOutputs(Model("claude-sonnet-4.6", structuredOutputs: true))).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SupportsAdaptiveThinkingRequiresAdvertisedTrue(CancellationToken ct)
    {
        await Assert.That(CopilotModelQuirks.SupportsAdaptiveThinking(null)).IsFalse();
        await Assert.That(CopilotModelQuirks.SupportsAdaptiveThinking(Model("m"))).IsFalse();
        await Assert.That(CopilotModelQuirks.SupportsAdaptiveThinking(Model("m", adaptiveThinking: true))).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ReasoningEffortReturnsAdvertisedListOrEmpty(CancellationToken ct)
    {
        await Assert.That(CopilotModelQuirks.ReasoningEffort(null).Count).IsEqualTo(0);
        await Assert.That(CopilotModelQuirks.ReasoningEffort(Model("m")).Count).IsEqualTo(0);
        await Assert.That(string.Join(",", CopilotModelQuirks.ReasoningEffort(Model("m", reasoningEffort: ["low", "high"]))))
            .IsEqualTo("low,high");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ModelWithoutCapabilitiesDoesNotSupportOutputConfigOrStructuredOutputs(CancellationToken ct)
    {
        var model = new CopilotModel { Id = JsonElement.Parse("\"claude-opus-5.5\"") };
        await Assert.That(CopilotModelQuirks.SupportsOutputConfig(model)).IsTrue();
        await Assert.That(CopilotModelQuirks.SupportsStructuredOutputs(model)).IsFalse();
        await Assert.That(CopilotModelQuirks.SupportsAdaptiveThinking(model)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
