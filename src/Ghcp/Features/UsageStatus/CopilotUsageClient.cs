using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.UpstreamDispatch;

namespace Ghcp.Features.UsageStatus;

/// <summary>
/// ghc-proxy's GitHub user call (<c>GET {githubApiBaseUrl}/copilot_internal/user</c>) with the GitHub
/// header profile and the resolved editor version. Shared by the loopback <c>/usage</c> route and
/// <c>ghcp check-usage</c>, so both go through one request shape.
/// </summary>
public sealed class CopilotUsageClient
{
    private const string UsagePath = "copilot_internal/user";

    private readonly UpstreamDispatcher _dispatcher;
    private readonly Uri _gitHubApiBaseUrl;
    private readonly string _gitHubToken;

    public CopilotUsageClient(UpstreamDispatcher dispatcher, Uri gitHubApiBaseUrl, string gitHubToken)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(gitHubApiBaseUrl);
        ArgumentException.ThrowIfNullOrEmpty(gitHubToken);

        _dispatcher = dispatcher;
        _gitHubApiBaseUrl = gitHubApiBaseUrl;
        _gitHubToken = gitHubToken;
    }

    public static CopilotUsageClient FromOptions(GhcpRuntimeOptions options, UpstreamDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new CopilotUsageClient(dispatcher, options.GitHubApiBaseUrl, options.GitHubToken);
    }

    public Task<HttpResponseMessage> GetAsync(CancellationToken cancellationToken) =>
        _dispatcher.GetGitHubAsync(_gitHubApiBaseUrl, UsagePath, _gitHubToken, cancellationToken);

    internal UpstreamTimeoutPolicy CreateTimeout(CancellationToken cancellationToken) =>
        _dispatcher.CreateTimeout(cancellationToken);
}
