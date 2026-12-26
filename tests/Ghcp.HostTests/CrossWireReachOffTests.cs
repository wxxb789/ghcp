using Ghcp.Kernel.Wire;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class CrossWireReachOffTests
{
    private static Task<TestApp> StartReachOffAsync(
        OverloadFallbackMap fallbackMap,
        Func<HttpMessageHandler, HttpMessageHandler> wrapPrimary) =>
        HostFixture.StartAsync(
            crossWireReach: false,
            overloadFallbacks: fallbackMap,
            upstreamQueueMaxRetries: 0,
            wrapPrimary: wrapPrimary);

    [Test, Timeout(10_000)]
    public Task ChatOnResponsesOnlyModelStaysChatPassthroughWithReachOff(CancellationToken ct) =>
        CrossWireParityTests.RunCaseAsync("ReachOff", "chat-responses-only", StartReachOffAsync, ct);

    [Test, Timeout(10_000)]
    public Task ChatOnMessagesOnlyModelStaysChatPassthroughWithReachOff(CancellationToken ct) =>
        CrossWireParityTests.RunCaseAsync("ReachOff", "chat-messages-only", StartReachOffAsync, ct);

    [Test, Timeout(10_000)]
    public Task ResponsesOnMessagesOnlyModelReturns400WithReachOff(CancellationToken ct) =>
        CrossWireParityTests.RunCaseAsync("ReachOff", "responses-messages-only", StartReachOffAsync, ct);
}
