using System.Net;

namespace Ghcp.HostTests;

/// <summary>
/// Fails a request whose base URL does not match its role, so an in-memory test proves ghcp uses the
/// GitHub API base for the exchange and <c>endpoints.api</c> for the Copilot wire.
/// </summary>
public sealed class MockBaseGuard : DelegatingHandler
{
    private const string TokenPath = "/copilot_internal/v2/token";

    private static readonly string[] GitHubApiPaths =
    [
        TokenPath,
        "/copilot_internal/user",
        "/user",
        "/login/device/code",
        "/login/oauth/access_token",
    ];

    private static readonly string[] EditorPaths =
    [
        "/__mock/editor-version",
    ];

    public MockBaseGuard(HttpMessageHandler innerHandler)
        : base(innerHandler)
    {
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Uri uri = request.RequestUri!;
        bool m365Path = uri.AbsolutePath.StartsWith("/api/v1/llmapi/", StringComparison.Ordinal);
        bool m365Host = uri.Host is "loki.delve.office.com" or "df.loki.delve.office.com" or "msit.loki.delve.office.com";
        string expectedHost = m365Path && m365Host
            ? uri.Host
            : GitHubApiPaths.Contains(uri.AbsolutePath, StringComparer.Ordinal)
            ? HostFixture.GitHubApiHost
            : EditorPaths.Contains(uri.AbsolutePath, StringComparer.Ordinal)
                ? HostFixture.EditorApiHost
                : HostFixture.CopilotApiHost;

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
