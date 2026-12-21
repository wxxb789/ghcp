namespace Ghcp.HostTests;

public sealed class MessagesTranslatedParityDispatchTests
{
    internal const int UnknownModelRow = 13;

    [Test, Timeout(10_000)]
    public Task UnknownModelBodyReachesChatUpstream(CancellationToken ct) =>
        MessagesTranslatedParityTests.AssertSelectionAsync(UnknownModelRow, ct);
}
