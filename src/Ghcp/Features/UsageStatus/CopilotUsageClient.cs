using Ghcp.Features.AccountRouting;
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

    private readonly UpstreamDispatcher? _dispatcher;
    private readonly Uri? _gitHubApiBaseUrl;
    private readonly string? _gitHubToken;
    private readonly AccountRuntimeAccessor? _accessor;

    public CopilotUsageClient(UpstreamDispatcher dispatcher, Uri gitHubApiBaseUrl, string gitHubToken)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(gitHubApiBaseUrl);
        ArgumentException.ThrowIfNullOrEmpty(gitHubToken);

        _dispatcher = dispatcher;
        _gitHubApiBaseUrl = gitHubApiBaseUrl;
        _gitHubToken = gitHubToken;
    }

    public CopilotUsageClient(AccountRuntimeAccessor accessor)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        _accessor = accessor;
    }

    public Task<HttpResponseMessage> GetAsync(CancellationToken cancellationToken)
    {
        if (_accessor is not null)
        {
            AccountRuntime runtime = _accessor.Current;
            if (runtime.GitHubApiBaseUrl is null || string.IsNullOrEmpty(runtime.GitHubToken))
            {
                throw new InvalidOperationException("The selected target has no GitHub credential.");
            }

            return runtime.Dispatcher.GetGitHubAsync(
                runtime.GitHubApiBaseUrl,
                UsagePath,
                runtime.GitHubToken,
                cancellationToken);
        }

        return _dispatcher!.GetGitHubAsync(_gitHubApiBaseUrl!, UsagePath, _gitHubToken!, cancellationToken);
    }

    /// <summary>Fetches and parses the Copilot usage payload for the dashboard quota projection.</summary>
    public async Task<CopilotUsage> GetQuotaAsync(CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await GetAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"usage request failed with HTTP {(int)response.StatusCode}");
        }

        byte[] body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (!CopilotUsage.TryParse(body, out CopilotUsage? usage) || usage is null)
        {
            throw new InvalidOperationException("the usage response is not valid");
        }

        return usage;
    }

    internal UpstreamTimeoutPolicy CreateTimeout(CancellationToken cancellationToken) =>
        (_accessor?.Current.Dispatcher ?? _dispatcher!).CreateTimeout(cancellationToken);
}
