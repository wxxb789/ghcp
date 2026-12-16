using System.Net;

namespace Ghcp.HostTests;

/// <summary>
/// Fails a request whose base URL does not match its role, so an in-memory test proves ghcp uses the
/// GitHub API base for the exchange and <c>endpoints.api</c> for the Copilot wire.
/// </summary>
public sealed class MockBaseGuard : DelegatingHandler
{
    private const string TokenPath = "/copilot_internal/v2/token";

    public MockBaseGuard(HttpMessageHandler innerHandler)
        : base(innerHandler)
    {
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Uri uri = request.RequestUri!;
        string expectedHost = uri.AbsolutePath == TokenPath ? HostFixture.GitHubApiHost : HostFixture.CopilotApiHost;

        if (!string.Equals(uri.Host, expectedHost, StringComparison.Ordinal))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    $"request for {uri.AbsolutePath} used base {uri.Host}; expected {expectedHost}"),
            });
        }

        return base.SendAsync(request, cancellationToken);
    }
}
