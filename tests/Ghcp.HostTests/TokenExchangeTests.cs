using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace Ghcp.HostTests;

public sealed class TokenExchangeTests
{
    [Test]
    public async Task RejectedExchangeFailsWithoutLeakingTheGitHubToken()
    {
        (WebApplication mock, TestServer server, _) = await HostFixture.StartMockAsync(tokenStatus: 401);

        try
        {
            GhcpRuntimeOptions options = HostFixture.GhcpOptions(server.CreateHandler);
            Exception? caught = await CaptureFailureAsync(options);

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

    [Test]
    public async Task MalformedExchangeBodyFailsWithOneLineAndNoToken()
    {
        (WebApplication mock, TestServer server, _) = await HostFixture.StartMockAsync(
            tokenBody: "<html><body>gateway error</body></html>");

        try
        {
            GhcpRuntimeOptions options = HostFixture.GhcpOptions(server.CreateHandler);
            Exception? caught = await CaptureFailureAsync(options);

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught is CopilotTokenExchangeException).IsTrue();
            string message = caught!.Message;
            await Assert.That(message.Contains("not valid JSON", StringComparison.Ordinal)).IsTrue();
            await Assert.That(message.Contains(options.GitHubToken, StringComparison.Ordinal)).IsFalse();
            await Assert.That(message.Contains('\r')).IsFalse();
            await Assert.That(message.Contains('\n')).IsFalse();
        }
        finally
        {
            await HostFixture.StopAsync(mock);
        }
    }

    [Test]
    [Arguments("""{"token":"\uD800"}""")]
    [Arguments("""{"token":"mock-copilot-token-0001","endpoints":{"api":"\uD800"}}""")]
    [Arguments("""{"\uD800\uD800\uD800":1,"token":"mock-copilot-token-0001"}""")]
    [Arguments("""{"token":"mock-copilot-token-0001","endpoints":{"\uD800\uD800\uD800":1,"api":"https://copilot.api.test"}}""")]
    public async Task ALoneSurrogateInTheTokenResponseIsAControlledExchangeError(string tokenBody)
    {
        (WebApplication mock, TestServer server, _) = await HostFixture.StartMockAsync(tokenBody: tokenBody);

        try
        {
            Exception? caught = await CaptureFailureAsync(HostFixture.GhcpOptions(server.CreateHandler));

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught is CopilotTokenExchangeException).IsTrue();
            await Assert.That(caught!.Message).IsEqualTo("token exchange failed: response does not carry a valid token");
        }
        finally
        {
            await HostFixture.StopAsync(mock);
        }
    }

    [Test]
    public async Task TokenExchangeOnTheCopilotBaseIsRejected()
    {
        (WebApplication mock, TestServer server, _) = await HostFixture.StartMockAsync();

        try
        {
            Exception? caught = await CaptureFailureAsync(
                HostFixture.GhcpOptions(new Uri($"https://{HostFixture.CopilotApiHost}/"), server.CreateHandler));

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught is CopilotTokenExchangeException).IsTrue();
            await Assert.That(caught!.Message.Contains("HTTP 400", StringComparison.Ordinal)).IsTrue();
        }
        finally
        {
            await HostFixture.StopAsync(mock);
        }
    }

    [Test]
    public async Task PlainHttpCopilotBaseOutsideLoopbackIsRejected()
    {
        (WebApplication mock, TestServer server, _) = await HostFixture.StartMockAsync(
            apiBaseOverride: "http://copilot.example.com");

        try
        {
            Exception? caught = await CaptureFailureAsync(HostFixture.GhcpOptions(server.CreateHandler));

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught is CopilotTokenExchangeException).IsTrue();
            await Assert.That(caught!.Message.Contains("https", StringComparison.Ordinal)).IsTrue();
        }
        finally
        {
            await HostFixture.StopAsync(mock);
        }
    }

    private static async Task<Exception?> CaptureFailureAsync(GhcpRuntimeOptions options)
    {
        try
        {
            await GhcpApplication.CreateAsync(options, configureBuilder: null, CancellationToken.None);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }
}
