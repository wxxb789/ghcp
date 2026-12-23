using Ghcp.Features.UpstreamDispatch;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.CodecTests;

public sealed class UpstreamRecoveryClientTimeoutTests
{
    [Test, Timeout(10_000)]
    [Arguments(CopilotHttpClientSetup.ClientName)]
    [Arguments(CopilotHttpClientSetup.GitHubClientName)]
    [Arguments(CopilotHttpClientSetup.EditorVersionClientName)]
    public async Task NamedClientsDoNotImposeTheirOwnDeadline(string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var services = new ServiceCollection();
        CopilotHttpClientSetup.AddUpstreamClients(services, null, null, null, null);
        await using ServiceProvider provider = services.BuildServiceProvider();
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(name);

        await Assert.That(client.Timeout).IsEqualTo(Timeout.InfiniteTimeSpan);
    }
}
