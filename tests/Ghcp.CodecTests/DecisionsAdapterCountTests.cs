using Ghcp.Kernel.Decisions;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DecisionsAdapterCountTests
{
    [Test]
    public async Task InboundAndOutboundDecisionAdaptersArePinned(CancellationToken ct)
    {
        _ = ct;
        Type[] inboundTypes =
        [
            typeof(Ghcp.Features.Decisions.DecisionsInboundAdapter),
            typeof(Ghcp.Features.SystemOne.SystemOneInboundAdapter),
        ];
        Type[] outboundTypes =
        [
            typeof(Ghcp.Features.CopilotDecisionsWire.CopilotDecisionsAdapter),
            typeof(Ghcp.Features.CopilotSystemOneWire.CopilotSystemOneAdapter),
        ];
        string[] inbound = inboundTypes
            .Where(static type => !type.IsAbstract && typeof(IDecisionInboundAdapter).IsAssignableFrom(type))
            .Select(static type => type.Namespace!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] outbound = outboundTypes
            .Where(static type => !type.IsAbstract && typeof(IDecisionOutboundWire).IsAssignableFrom(type))
            .Select(static type => type.Namespace!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        await Assert.That(inbound.SequenceEqual(["Ghcp.Features.Decisions", "Ghcp.Features.SystemOne"])).IsTrue();
        await Assert.That(outbound.SequenceEqual(["Ghcp.Features.CopilotDecisionsWire", "Ghcp.Features.CopilotSystemOneWire"]))
            .IsTrue();
        await Assert.That(typeof(DecisionQuestionSet).Namespace).IsEqualTo("Ghcp.Kernel.Decisions");
    }
}
