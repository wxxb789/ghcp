using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Hosting;

namespace Ghcp.HostTests;

public sealed class TokenExchangeTests
{
    [Test]
    public async Task RejectedExchangeFailsWithoutLeakingTheGitHubToken()
    {
        (WebApplication mock, TestServer server) = await HostFixture.StartMockAsync(tokenStatus: 401);

        try
        {
            GhcpRuntimeOptions options = HostFixture.GhcpOptions(server.CreateHandler);
            Exception? caught = null;

            try
            {
                await GhcpApplication.CreateAsync(options, configureBuilder: null, CancellationToken.None);
            }
            catch (Exception ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught is CopilotTokenExchangeException).IsTrue();
            string message = caught!.Message;
            await Assert.That(message.Contains("HTTP 401", StringComparison.Ordinal)).IsTrue();
            await Assert.That(message.Contains(options.GitHubToken, StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            await HostFixture.StopAsync(mock);
        }
    }
}
