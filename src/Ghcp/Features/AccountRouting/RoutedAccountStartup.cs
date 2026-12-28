using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubEnterpriseDomain;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.M365Target;
using Ghcp.Features.RequestGuard;
using Ghcp.Features.ResponsesEmulator;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;
using Credential = Ghcp.Features.M365BrokerCredential.M365BrokerCredential;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;
using Target = Ghcp.Features.M365Target.M365Target;

namespace Ghcp.Features.AccountRouting;

/// <summary>
/// The routed startup composition (ghc-proxy <c>setupRoutedAccounts</c>, <c>src/start.ts:437-541</c>):
/// compile and reject unsupported routed settings, build one isolated runtime per routed GitHub
/// target, initialize each token and catalog once, and publish the table through Hosting.
/// </summary>
public sealed class RoutedAccountStartup
{
    private readonly RoutedHostingContext _context;
    private readonly RoutedHostingFactories _factories;

    public RoutedAccountStartup(RoutedHostingContext context, RoutedHostingFactories factories)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(factories);
        _context = context;
        _factories = factories;
    }

    /// <summary>
    /// StartCommand's routed selection: compile against the credential account names, refuse the
    /// reserved m365 target and routed credentials carrying a GHE domain, and build plain target
    /// descriptors. Runs before any runtime or upstream call.
    /// </summary>
    public static RoutedAccountStartupInput Prepare(
        AccountRoutingConfig routing,
        IReadOnlyDictionary<string, RoutedAccountCredential> credentials,
        Uri gitHubApiBaseUrl,
        string accountType,
        bool gitHubApiBaseUrlOverridden = true,
        RoutedM365Settings? m365 = null)
    {
        ArgumentNullException.ThrowIfNull(routing);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(gitHubApiBaseUrl);

        CompiledAccountRouting compiled = AccountRoutingCompiler.Compile(routing, credentials.Keys);
        RoutedM365Settings m365Settings = m365 ?? new(M365BrokerOptions.Default, M365TargetEndpoints.Default);

        var targets = new List<RoutedAccountDescriptor>();
        foreach (string target in compiled.Kinds.Keys)
        {
            if (compiled.Kinds[target] == AccountTargetKind.M365)
            {
                targets.Add(new RoutedAccountDescriptor(
                    target,
                    null,
                    null,
                    accountType,
                    null,
                    AccountTargetKind.M365,
                    m365Settings));
                continue;
            }

            RoutedAccountCredential credential = credentials[target];
            CopilotAccountType parsedAccountType =
                CopilotAccountTypeDefaults.ParseOrDefault(accountType, onInvalidWarning: null);
            var gheTarget = new GheDomainTarget
            {
                GheDomain = credential.GheDomain,
                AccountType = ToGheAccountType(parsedAccountType),
            };
            GheDomainApplication.Apply(gheTarget, credential.GheDomain);
            GitHubEnterpriseUrls urls = GitHubEnterpriseUrls.Resolve(
                credential.GheDomain,
                baseUrlOverride: null,
                apiBaseUrlOverride: gitHubApiBaseUrlOverridden ? gitHubApiBaseUrl : null);

            targets.Add(new RoutedAccountDescriptor(
                target,
                credential.GitHubToken,
                urls.ApiBaseUrl,
                FromGheAccountType(gheTarget.AccountType),
                credential.GheDomain));
        }

        return new RoutedAccountStartupInput(compiled, targets, m365Settings);
    }

    /// <summary>
    /// Builds a replacement M365 runtime for the dashboard account operations (Goal 0019c), using
    /// the same composition as startup so an endpoint change keeps the admission/dispatcher wiring.
    /// </summary>
    public AccountRuntime CreateM365Runtime(
        RoutedM365Settings settings,
        string? hostname,
        bool isDefault,
        GhcpRuntimeOptions options)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);
        var target = new RoutedAccountDescriptor(
            AccountRoutingCompiler.ReservedM365Target,
            null,
            null,
            options.AccountType,
            null,
            AccountTargetKind.M365,
            settings);
        return BuildM365Runtime(target, hostname, isDefault, options);
    }

    public async Task BuildLegacyAsync(
        GhcpRuntimeOptions options,
        RoutedLegacyRuntime legacy,
        AccountRuntimeAccessor accessor,
        AccountRuntimeTable table,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(legacy);
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(table);

        var target = new RoutedAccountDescriptor(
            string.IsNullOrEmpty(options.LegacyAccountName) ? "default" : options.LegacyAccountName,
            options.GitHubToken,
            options.GitHubApiBaseUrl,
            options.AccountType,
            options.GheDomain);
        RequestRateLimiter? limiter = CreateRateLimiter(target, options);
        var runtime = new AccountRuntime
        {
            Name = target.AccountName,
            TargetKind = AccountTargetKind.Github,
            Hostname = null,
            IsDefault = true,
            AccountType = target.AccountType,
            GitHubLogin = legacy.GitHubLogin,
            GitHubValidatedAt = legacy.GitHubLogin is not null ? _context.TimeProvider.GetUtcNow() : null,
            GitHubToken = target.GitHubToken,
            GitHubApiBaseUrl = target.GitHubApiBaseUrl,
            GheDomain = target.GheDomain,
            Bearer = legacy.Bearer,
            Catalog = legacy.Catalog,
            Queue = legacy.Queue,
            Dispatcher = legacy.Dispatcher,
            Limiter = limiter,
            Guard = CreateGuard(limiter),
            ResponsesEmulator = CreateEmulator(options, _context.TimeProvider),
        };
        try
        {
            await InitializeAsync(runtime, accessor, cancellationToken);
        }
        catch
        {
            await DisposeBearerAsync(runtime);
            throw;
        }

        table.ConfigureLegacy(runtime);
    }

    public async Task BuildRoutedAsync(
        RoutedAccountStartupInput input,
        GhcpRuntimeOptions options,
        AccountRuntimeAccessor accessor,
        AccountRuntimeTable table,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(table);

        var descriptors = new Dictionary<string, RoutedAccountDescriptor>(StringComparer.Ordinal);
        foreach (RoutedAccountDescriptor descriptor in input.Targets)
        {
            descriptors[descriptor.AccountName] = descriptor;
        }

        var runtimes = new List<AccountRuntime>();
        AccountRuntime? firstRuntime = null;
        try
        {
            foreach ((string accountName, AccountTargetKind kind) in input.Routing.Kinds)
            {
                if (!descriptors.TryGetValue(accountName, out RoutedAccountDescriptor? target))
                {
                    throw new InvalidOperationException(
                        $"No runtime exists for account {AccountRoutingCompiler.Quote(accountName)}.");
                }

                string? hostname = DedicatedHostname(input.Routing, accountName);
                bool isDefault = string.Equals(accountName, input.Routing.DefaultAccount, StringComparison.Ordinal);
                AccountRuntime runtime = BuildRuntime(target, kind, hostname, isDefault, options, firstRuntime);
                runtimes.Add(runtime);
                firstRuntime ??= runtime;
            }

            foreach (AccountRuntime runtime in runtimes)
            {
                await InitializeAsync(runtime, accessor, cancellationToken);
            }
        }
        catch
        {
            foreach (AccountRuntime runtime in runtimes)
            {
                await DisposeBearerAsync(runtime);
            }

            throw;
        }

        table.Configure(input.Routing, runtimes);
    }

    private AccountRuntime BuildRuntime(
        RoutedAccountDescriptor target,
        AccountTargetKind kind,
        string? hostname,
        bool isDefault,
        GhcpRuntimeOptions options,
        AccountRuntime? firstRuntime)
    {
        if (kind == AccountTargetKind.M365)
        {
            return BuildM365Runtime(target, hostname, isDefault, options);
        }

        IUpstreamBearerSource bearer = CreateBearer(target);
        UpstreamAdmissionQueue queue = CreateQueue(target, options);
        UpstreamDispatcher dispatcher = CreateDispatcher(queue);
        ModelCatalogCache catalog = CreateCatalog(target, bearer, dispatcher);
        RequestRateLimiter? limiter = CreateRateLimiter(target, options);
        return new AccountRuntime
        {
            Name = target.AccountName,
            TargetKind = kind,
            Hostname = hostname,
            IsDefault = isDefault,
            AccountType = target.AccountType,
            GitHubToken = target.GitHubToken,
            GitHubApiBaseUrl = target.GitHubApiBaseUrl,
            GheDomain = target.GheDomain,
            Bearer = bearer,
            Catalog = catalog,
            Queue = queue,
            Dispatcher = dispatcher,
            Limiter = limiter,
            Guard = CreateGuard(limiter),
            ResponsesEmulator = CreateEmulator(options, _context.TimeProvider),
        };
    }

    private AccountRuntime BuildM365Runtime(
        RoutedAccountDescriptor target,
        string? hostname,
        bool isDefault,
        GhcpRuntimeOptions options)
    {
        RoutedM365Settings settings = target.M365
            ?? new RoutedM365Settings(M365BrokerOptions.Default, M365TargetEndpoints.Default);
        UpstreamAdmissionQueue queue = CreateQueue(target, options);
        UpstreamDispatcher dispatcher = CreateDispatcher(queue);
        Credential credential = Credential.Create(_context.Services, settings.Options);
        var m365Target = new Target(credential, settings.Endpoint, dispatcher);
        RequestRateLimiter? limiter = CreateRateLimiter(target, options);
        return new AccountRuntime
        {
            Name = target.AccountName,
            TargetKind = AccountTargetKind.M365,
            Hostname = hostname,
            IsDefault = isDefault,
            AccountType = target.AccountType,
            GitHubToken = null,
            GitHubApiBaseUrl = null,
            GheDomain = null,
            Bearer = m365Target,
            Catalog = m365Target.Catalog,
            Queue = queue,
            Dispatcher = dispatcher,
            Limiter = limiter,
            Guard = CreateGuard(limiter),
            M365 = m365Target.State,
            ResponsesEmulator = CreateEmulator(options, _context.TimeProvider),
        };
    }

    internal static ResponsesEmulatorState? CreateEmulator(GhcpRuntimeOptions options, TimeProvider timeProvider) =>
        options.ResponsesOfficialEmulator
            ? new ResponsesEmulatorState(new ResponsesEmulatorSettings(
                TtlSeconds: options.ResponsesOfficialEmulatorTtlSeconds,
                TimeProvider: timeProvider))
            : null;

    private static async Task InitializeAsync(
        AccountRuntime runtime,
        AccountRuntimeAccessor accessor,
        CancellationToken cancellationToken)
    {
        using IDisposable scope = accessor.Bind(runtime);
        if (runtime.TargetKind == AccountTargetKind.M365)
        {
            if (runtime.Bearer is Target m365Target)
            {
                await m365Target.InitializeAsync(cancellationToken);
            }

            return;
        }

        await ((CopilotBearerSource)runtime.Bearer).InitializeAsync(cancellationToken);
        await runtime.Catalog.InitializeAsync(cancellationToken);
    }

    private static ValueTask DisposeBearerAsync(AccountRuntime runtime) =>
        runtime.Bearer is IAsyncDisposable disposable ? disposable.DisposeAsync() : ValueTask.CompletedTask;

    private RequestGuardChain? CreateGuard(RequestRateLimiter? limiter) =>
        limiter is null && _context.ApprovalGate is null ? null : new RequestGuardChain(limiter, _context.ApprovalGate);

    private CopilotBearerSource CreateBearer(RoutedAccountDescriptor target)
    {
        var accountType = CopilotTokenExchange.CopilotAccountTypeDefaults.ParseOrDefault(target.AccountType, onInvalidWarning: null);
        return new CopilotBearerSource(
            target.GitHubApiBaseUrl!,
            target.GitHubToken!,
            accountType,
            _context.EditorVersion,
            _context.HttpClientFactory,
            _context.TimeProvider,
            _context.ShowToken,
            _context.ConsoleOut,
            _context.LoggerFactory.CreateLogger<CopilotBearerSource>());
    }

    private static ModelCatalogCache CreateCatalog(
        RoutedAccountDescriptor target,
        IUpstreamBearerSource bearer,
        UpstreamDispatcher dispatcher) => new(dispatcher, bearer);

    private UpstreamAdmissionQueue CreateQueue(RoutedAccountDescriptor target, GhcpRuntimeOptions options) =>
        new(_context.TimeProvider, options.UpstreamQueueConcurrency, 1000, _context.AdmissionObserver);

    private UpstreamDispatcher CreateDispatcher(UpstreamAdmissionQueue queue) =>
        _factories.CreateDispatcher(queue);

    private RequestRateLimiter? CreateRateLimiter(RoutedAccountDescriptor target, GhcpRuntimeOptions options) =>
        options.RateLimitSeconds > 0 ? _factories.CreateRateLimiter() : null;

    private static string? DedicatedHostname(CompiledAccountRouting routing, string accountName)
    {
        foreach ((string hostname, string name) in routing.Hostnames)
        {
            if (string.Equals(name, accountName, StringComparison.Ordinal))
            {
                return hostname;
            }
        }

        return null;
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
}
