using System.Globalization;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.DashboardAccounts;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubDeviceFlow;
using Ghcp.Features.GitHubEnterpriseDomain;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.RequestGuard;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Platform;
using Microsoft.Extensions.Logging;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Hosting;

/// <summary>
/// Hosting side of dashboard device authentication (<c>src/accounts/device-auth.ts:69-136</c>):
/// resolves the account's GitHub web/API bases, runs the device code and token poll, verifies the
/// GitHub user, initializes an isolated runtime and returns its refresh-loop stop callback.
/// </summary>
public sealed class DeviceAuthenticationFlow : IAccountAuthenticationFlow
{
    private readonly RoutedHostingContext _context;
    private readonly RoutedHostingFactories _factories;
    private readonly GhcpRuntimeOptions _options;
    private readonly GitHubDeviceFlowClient _deviceFlow;

    public DeviceAuthenticationFlow(
        RoutedHostingContext context,
        RoutedHostingFactories factories,
        GhcpRuntimeOptions options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(factories);
        ArgumentNullException.ThrowIfNull(options);
        _context = context;
        _factories = factories;
        _options = options;
        _deviceFlow = new GitHubDeviceFlowClient(
            context.HttpClientFactory,
            context.TimeProvider,
            new UnusedProcessLauncher(),
            context.LoggerFactory.CreateLogger<GitHubDeviceFlowClient>());
    }

    public async Task<AccountAuthenticationStart> BeginAsync(
        AccountAuthenticationStartRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        GitHubEnterpriseUrls urls = GitHubEnterpriseUrls.Resolve(
            request.GheDomain,
            _options.GitHubBaseUrlOverride,
            _options.GitHubApiBaseUrlOverride);
        DeviceCodeGrant grant = await _deviceFlow.RequestDeviceCodeAsync(urls.BaseUrl, cancellationToken)
            .ConfigureAwait(false);
        DateTimeOffset expiresAt = _context.TimeProvider.GetUtcNow().AddSeconds(grant.ExpiresInSeconds);
        var authorization = new AccountDeviceAuthorization(
            expiresAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            grant.IntervalSeconds,
            grant.UserCode,
            grant.VerificationUri.AbsoluteUri);
        Task<AuthenticatedAccount> completion = CompleteAsync(request, urls, grant, cancellationToken);
        return new AccountAuthenticationStart(authorization, completion);
    }

    private async Task<AuthenticatedAccount> CompleteAsync(
        AccountAuthenticationStartRequest request,
        GitHubEnterpriseUrls urls,
        DeviceCodeGrant grant,
        CancellationToken cancellationToken)
    {
        string githubToken = await _deviceFlow.PollAccessTokenAsync(urls.BaseUrl, grant, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        GitHubUserIdentity identity = await _deviceFlow.GetUserAsync(urls.ApiBaseUrl, githubToken, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        AccountRuntime runtime = BuildRuntime(request, urls, githubToken, identity.Login);
        var bearer = (CopilotBearerSource)runtime.Bearer;
        Action stopRefresh = () => bearer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        bool activated = false;
        try
        {
            await bearer.InitializeAsync(cancellationToken).ConfigureAwait(false);
            activated = true;
            cancellationToken.ThrowIfCancellationRequested();
            await runtime.Catalog.InitializeAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch
        {
            if (activated)
            {
                stopRefresh();
            }
            else
            {
                await bearer.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }

        return new AuthenticatedAccount(githubToken, runtime, stopRefresh);
    }

    private AccountRuntime BuildRuntime(
        AccountAuthenticationStartRequest request,
        GitHubEnterpriseUrls urls,
        string githubToken,
        string githubLogin)
    {
        CopilotAccountType parsedAccountType =
            CopilotAccountTypeDefaults.ParseOrDefault(_options.AccountType, onInvalidWarning: null);
        var target = new GheDomainTarget
        {
            GheDomain = request.GheDomain,
            AccountType = ToGheAccountType(parsedAccountType),
        };
        GheDomainApplication.Apply(target, request.GheDomain);
        string accountType = FromGheAccountType(target.AccountType);
        CopilotAccountType runtimeAccountType =
            CopilotAccountTypeDefaults.ParseOrDefault(accountType, onInvalidWarning: null);
        var bearer = new CopilotBearerSource(
            urls.ApiBaseUrl,
            githubToken,
            runtimeAccountType,
            _context.EditorVersion,
            _context.HttpClientFactory,
            _context.TimeProvider,
            showToken: false,
            _context.ConsoleOut,
            _context.LoggerFactory.CreateLogger<CopilotBearerSource>());
        var queue = new UpstreamAdmissionQueue(
            _context.TimeProvider,
            _options.UpstreamQueueConcurrency,
            1000,
            _context.AdmissionObserver);
        var dispatcher = _factories.CreateDispatcher(queue);
        var catalog = new ModelCatalogCache(dispatcher, bearer);
        RequestRateLimiter? limiter = _options.RateLimitSeconds > 0 ? _factories.CreateRateLimiter() : null;
        RequestGuardChain? guard = limiter is null && _context.ApprovalGate is null
            ? null
            : new RequestGuardChain(limiter, _context.ApprovalGate);
        return new AccountRuntime
        {
            Name = request.AccountName,
            TargetKind = AccountTargetKind.Github,
            Hostname = request.Hostname,
            IsDefault = false,
            AccountType = accountType,
            GitHubLogin = githubLogin,
            GitHubValidatedAt = _context.TimeProvider.GetUtcNow(),
            GitHubToken = githubToken,
            GitHubApiBaseUrl = urls.ApiBaseUrl,
            GheDomain = request.GheDomain,
            Bearer = bearer,
            Catalog = catalog,
            Queue = queue,
            Dispatcher = dispatcher,
            Limiter = limiter,
            Guard = guard,
            ResponsesEmulator = RoutedAccountStartup.CreateEmulator(_options, _context.TimeProvider),
        };
    }

    private static GheAccountType ToGheAccountType(CopilotAccountType accountType) => accountType switch
    {
        CopilotAccountType.Business => GheAccountType.Business,
        CopilotAccountType.Enterprise => GheAccountType.Enterprise,
        _ => GheAccountType.Individual,
    };

    private static string FromGheAccountType(GheAccountType accountType) => accountType switch
    {
        GheAccountType.Business => "business",
        GheAccountType.Enterprise => "enterprise",
        _ => "individual",
    };

    private sealed class UnusedProcessLauncher : IExternalProcessLauncher
    {
        public void OpenUrl(Uri url) => throw new NotSupportedException();

        public Task<ExternalProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            TimeSpan deadline,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
