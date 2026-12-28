using Ghcp.Features.AccountRouting;
using Ghcp.Features.DashboardRefresh;
using Ghcp.Features.GitHubDeviceFlow;
using Ghcp.Platform;
using Microsoft.Extensions.Logging;

namespace Ghcp.Hosting;

/// <summary>
/// Hosting identity delegate for dashboard metadata refresh: calls GitHub <c>/user</c> with the
/// bound runtime's token/API base and updates login/validatedAt atomically on success.
/// </summary>
public sealed class AccountIdentityRefresher : IAccountIdentityRefresher
{
    private readonly AccountRuntimeAccessor _accessor;
    private readonly GitHubDeviceFlowClient _client;
    private readonly TimeProvider _timeProvider;

    public AccountIdentityRefresher(
        AccountRuntimeAccessor accessor,
        IHttpClientFactory httpClientFactory,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _accessor = accessor;
        _timeProvider = timeProvider;
        _client = new GitHubDeviceFlowClient(
            httpClientFactory,
            timeProvider,
            new IdentityRefreshProcessLauncher(),
            loggerFactory.CreateLogger<GitHubDeviceFlowClient>());
    }

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        AccountRuntime runtime = _accessor.Current;
        if (string.IsNullOrEmpty(runtime.GitHubToken) || runtime.GitHubApiBaseUrl is null)
        {
            throw new InvalidOperationException("GitHub identity refresh requires a GitHub account runtime.");
        }

        GitHubUserIdentity identity = await _client
            .GetUserAsync(runtime.GitHubApiBaseUrl, runtime.GitHubToken, cancellationToken)
            .ConfigureAwait(false);
        lock (runtime)
        {
            runtime.GitHubLogin = identity.Login;
            runtime.GitHubValidatedAt = _timeProvider.GetUtcNow();
        }
    }

    private sealed class IdentityRefreshProcessLauncher : IExternalProcessLauncher
    {
        public void OpenUrl(Uri url) => throw new NotSupportedException();

        public Task<ExternalProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            TimeSpan deadline,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
