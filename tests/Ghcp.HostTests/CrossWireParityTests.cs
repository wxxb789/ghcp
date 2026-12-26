namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class CrossWireParityTests
{
    [Test, Timeout(10_000)]
    public Task ChatToResponsesMinimal(CancellationToken ct) =>
        CrossWireHostFixture.RunCaseAsync("Parity", "chat-to-responses-minimal", generate: false, ct);

    [Test, Timeout(10_000)]
    public Task ChatToResponsesTool(CancellationToken ct) =>
        CrossWireHostFixture.RunCaseAsync("Parity", "chat-to-responses-tool", generate: false, ct);

    [Test, Timeout(10_000)]
    public Task ChatToResponsesStream(CancellationToken ct) =>
        CrossWireHostFixture.RunCaseAsync("Parity", "chat-to-responses-stream", generate: false, ct);

    [Test, Timeout(10_000)]
    public Task ChatToMessagesMinimal(CancellationToken ct) =>
        CrossWireHostFixture.RunCaseAsync("Parity", "chat-to-messages-minimal", generate: false, ct);

    [Test, Timeout(10_000)]
    public Task ChatToMessagesTool(CancellationToken ct) =>
        CrossWireHostFixture.RunCaseAsync("Parity", "chat-to-messages-tool", generate: false, ct);

    [Test, Timeout(10_000)]
    public Task ChatToMessagesStream(CancellationToken ct) =>
        CrossWireHostFixture.RunCaseAsync("Parity", "chat-to-messages-stream", generate: false, ct);

    [Test, Timeout(10_000)]
    public Task ResponsesToMessagesMinimal(CancellationToken ct) =>
        CrossWireHostFixture.RunCaseAsync("Parity", "responses-to-messages-minimal", generate: false, ct);

    [Test, Timeout(10_000)]
    public Task ResponsesToMessagesTool(CancellationToken ct) =>
        CrossWireHostFixture.RunCaseAsync("Parity", "responses-to-messages-tool", generate: false, ct);

    [Test, Timeout(10_000)]
    public Task ResponsesToMessagesStream(CancellationToken ct) =>
        CrossWireHostFixture.RunCaseAsync("Parity", "responses-to-messages-stream", generate: false, ct);

    [Test, Timeout(10_000)]
    public Task FallbackToSameWireResponsesTargetSucceeds(CancellationToken ct) =>
        CrossWireHostFixture.RunCaseAsync("Parity", "fallback-same-wire", generate: false, ct);

    [Test, Timeout(10_000)]
    public Task FallbackToDifferentWireRejected(CancellationToken ct) =>
        CrossWireHostFixture.RunCaseAsync("Parity", "fallback-different-wire", generate: false, ct);
}
