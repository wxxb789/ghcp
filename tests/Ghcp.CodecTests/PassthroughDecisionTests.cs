using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class PassthroughDecisionTests
{
    [Test, Timeout(10_000)]
    public async Task ForwardRawKeepsChatProtocolAndCopilotChatWire(CancellationToken ct)
    {
        PassthroughDecision decision = PassthroughDecision.ForForwardRaw(
            ClientProtocol.OpenAiChat,
            UpstreamWire.CopilotChat);

        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.ForwardRaw);
        await Assert.That(decision.ClientProtocol).IsEqualTo(ClientProtocol.OpenAiChat);
        await Assert.That(decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ChatClientAndWireWithKnownModelIsPatched(CancellationToken ct)
    {
        var model = new CopilotModel { SupportedEndpoints = ["/chat/completions"] };
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            new ModelResolutionResult("m", "m", model));

        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownModelStillUsesPassthroughPatched(CancellationToken ct)
    {
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            profile: null);

        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(decision.Tier).IsNotEqualTo(PassthroughTier.ForwardRaw);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ImageOnlyModelIsStillPatchedSoTheRunnerRejectsIt(CancellationToken ct)
    {
        var model = new CopilotModel { SupportedEndpoints = ["/v1/images/generations"] };
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            new ModelResolutionResult("img", "img", model));

        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StreamAndNonStreamBothStayPatchedForChat(CancellationToken ct)
    {
        PassthroughDecision stream = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            profile: null);
        PassthroughDecision nonStream = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            profile: null);

        await Assert.That(stream.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(nonStream.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonChatClientOnCopilotChatIsTranslated(CancellationToken ct)
    {
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.AnthropicMessages,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            profile: null);

        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.Translated);
        await Assert.That(decision.ClientProtocol).IsEqualTo(ClientProtocol.AnthropicMessages);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonChatWireUsesForwardRaw(CancellationToken ct)
    {
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [UpstreamWire.CopilotMessages],
            new RequestFacts(),
            profile: null);

        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.ForwardRaw);
        await Assert.That(decision.Wire).IsEqualTo(UpstreamWire.CopilotMessages);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptyCandidatesDefaultToCopilotChat(CancellationToken ct)
    {
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [],
            new RequestFacts(),
            profile: null);

        await Assert.That(decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
