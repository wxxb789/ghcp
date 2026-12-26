using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.RequestGuard;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamDispatch;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.AccountRouting;

/// <summary>
/// The routed startup composition (ghc-proxy <c>setupRoutedAccounts</c>, <c>src/start.ts:437-541</c>):
/// compile and reject unsupported routed settings, build one isolated runtime per routed GitHub
/// target, initialize each token and catalog once, and publish the table through Hosting.
/// </summary>
public sealed class RoutedAccountStartup
{
    public const string M365NotAvailableMessage =
        "accountRouting target \"m365\" is not available until Goal 0019b.";

    public const string GheAccountRefusalMessage = "GHE accounts need Goal 0013.";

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
        string accountType)
    {
        ArgumentNullException.ThrowIfNull(routing);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(gitHubApiBaseUrl);

        CompiledAccountRouting compiled = AccountRoutingCompiler.Compile(routing, credentials.Keys);
        foreach ((string target, AccountTargetKind kind) in compiled.Kinds)
        {
            if (kind == AccountTargetKind.M365)
            {
                throw new InvalidOperationException(M365NotAvailableMessage);
            }
        }

        var targets = new List<RoutedAccountDescriptor>();
        foreach (string target in compiled.Kinds.Keys)
        {
            if (!credentials.TryGetValue(target, out RoutedAccountCredential? credential))
            {
                throw new InvalidOperationException(
                    $"accountRouting selects missing account {AccountRoutingCompiler.Quote(target)}.");
            }

            if (!string.IsNullOrEmpty(credential.GheDomain))
            {
                throw new InvalidOperationException(GheAccountRefusalMessage);
            }

            targets.Add(new RoutedAccountDescriptor(
                target,
                credential.GitHubToken,
                gitHubApiBaseUrl,
                accountType,
                credential.GheDomain));
        }

        return new RoutedAccountStartupInput(compiled, targets);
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
            "default",
            options.GitHubToken,
            options.GitHubApiBaseUrl,
            options.AccountType,
            GheDomain: null);
        RequestRateLimiter? limiter = CreateRateLimiter(target, options);
        var runtime = new AccountRuntime
        {
            Name = target.AccountName,
            TargetKind = AccountTargetKind.Github,
            Hostname = null,
            IsDefault = true,
            GitHubToken = target.GitHubToken,
            GitHubApiBaseUrl = target.GitHubApiBaseUrl,
            Bearer = legacy.Bearer,
            Catalog = legacy.Catalog,
            Queue = legacy.Queue,
            Dispatcher = legacy.Dispatcher,
            Limiter = limiter,
            Guard = new RequestGuardChain(limiter, _context.ApprovalGate),
        };
        try
        {
            await InitializeAsync(runtime, accessor, cancellationToken);
        }
        catch
        {
            await runtime.Bearer.DisposeAsync();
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
                if (kind == AccountTargetKind.M365)
                {
                    throw new InvalidOperationException(M365NotAvailableMessage);
                }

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
                await runtime.Bearer.DisposeAsync();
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
        CopilotBearerSource bearer = CreateBearer(target);
        UpstreamAdmissionQueue queue = CreateQueue(target, options);
        UpstreamDispatcher dispatcher = CreateDispatcher(target, queue);
        ModelCatalogCache catalog = CreateCatalog(target, bearer, dispatcher);
        RequestRateLimiter? limiter = CreateRateLimiter(target, options);
        return new AccountRuntime
        {
            Name = target.AccountName,
            TargetKind = kind,
            Hostname = hostname,
            IsDefault = isDefault,
            GitHubToken = target.GitHubToken,
            GitHubApiBaseUrl = target.GitHubApiBaseUrl,
            Bearer = bearer,
            Catalog = catalog,
            Queue = queue,
            Dispatcher = dispatcher,
            Limiter = limiter,
            Guard = new RequestGuardChain(limiter, _context.ApprovalGate),
        };
    }

    private static async Task InitializeAsync(
        AccountRuntime runtime,
        AccountRuntimeAccessor accessor,
        CancellationToken cancellationToken)
    {
        using IDisposable scope = accessor.Bind(runtime);
        await runtime.Bearer.InitializeAsync(cancellationToken);
        await runtime.Catalog.InitializeAsync(cancellationToken);
    }

    private CopilotBearerSource CreateBearer(RoutedAccountDescriptor target)
    {
        return new CopilotBearerSource(
            target.GitHubApiBaseUrl,
            target.GitHubToken,
            _context.AccountType,
            _context.EditorVersion,
            _context.HttpClientFactory,
            _context.TimeProvider,
            _context.ShowToken,
            _context.ConsoleOut,
            _context.LoggerFactory.CreateLogger<CopilotBearerSource>());
    }

    private static ModelCatalogCache CreateCatalog(
        RoutedAccountDescriptor target,
        CopilotBearerSource bearer,
        UpstreamDispatcher dispatcher) => new(dispatcher, bearer);

    private UpstreamAdmissionQueue CreateQueue(RoutedAccountDescriptor target, GhcpRuntimeOptions options) =>
        new(_context.TimeProvider, options.UpstreamQueueConcurrency, 1000, _context.AdmissionObserver);

    private UpstreamDispatcher CreateDispatcher(RoutedAccountDescriptor target, UpstreamAdmissionQueue queue) =>
        _factories.CreateDispatcher(target.AccountName, queue);

    private RequestRateLimiter? CreateRateLimiter(RoutedAccountDescriptor target, GhcpRuntimeOptions options) =>
        options.RateLimitSeconds > 0 ? _factories.CreateRateLimiter(target.AccountName) : null;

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
}
