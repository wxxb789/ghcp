namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class CrossWireReachOffTests
{
    [Test, Timeout(10_000)]
    public Task ChatOnResponsesOnlyModelStaysChatPassthroughWithReachOff(CancellationToken ct) =>
        CrossWireHostFixture.RunCaseAsync("ReachOff", "chat-responses-only", generate: false, ct);

    [Test, Timeout(10_000)]
    public Task ChatOnMessagesOnlyModelStaysChatPassthroughWithReachOff(CancellationToken ct) =>
        CrossWireHostFixture.RunCaseAsync("ReachOff", "chat-messages-only", generate: false, ct);

    [Test, Timeout(10_000)]
    public Task ResponsesOnMessagesOnlyModelReturns400WithReachOff(CancellationToken ct) =>
        CrossWireHostFixture.RunCaseAsync("ReachOff", "responses-messages-only", generate: false, ct);
}
