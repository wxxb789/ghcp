namespace Ghcp.CodecTests;

public sealed class AnthropicToChatResponseIdTests
{
    internal const string Fixture = "usage-zero-cache";

    [Test, Timeout(10_000)]
    public Task PreservesUpstreamResponseId(CancellationToken ct) => AnthropicToChatResponseTests.AssertNonStreamAsync(Fixture);
}
