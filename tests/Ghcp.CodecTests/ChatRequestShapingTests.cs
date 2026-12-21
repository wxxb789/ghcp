namespace Ghcp.CodecTests;

public sealed class ChatRequestShapingTests
{
    public static IEnumerable<string> ChatCases() => ["sys-null", "agent-turns", "budget-only-null-effort"];

    public static IEnumerable<string> MessagesCases() => ["cache-and-citations"];

    [Test, MethodDataSource(nameof(ChatCases)), Timeout(10_000)]
    public Task ChatPassthroughMatchesOracle(string name, CancellationToken ct) =>
        CopilotChatWireRequestTests.AssertRequestFixtureAsync(name, ct);

    [Test, MethodDataSource(nameof(MessagesCases)), Timeout(10_000)]
    public Task MessagesTranslationMatchesOracle(string name, CancellationToken ct) =>
        AnthropicToChatRequestTests.AssertRequestFixtureAsync(name, ct);
}
