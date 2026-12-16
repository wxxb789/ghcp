using Ghcp.Features.GenerativePipeline;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class PassthroughDecisionTests
{
    [Test]
    public async Task ForwardRawKeepsChatProtocolAndCopilotChatWire()
    {
        PassthroughDecision decision = PassthroughDecision.ForForwardRaw(
            ClientProtocol.OpenAiChat,
            UpstreamWire.CopilotChat);

        await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.ForwardRaw);
        await Assert.That(decision.ClientProtocol).IsEqualTo(ClientProtocol.OpenAiChat);
        await Assert.That(decision.Wire).IsEqualTo(UpstreamWire.CopilotChat);
    }
}
