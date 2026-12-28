using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Kernel.DashboardWire;
using Ghcp.Platform;
using Credential = Ghcp.Features.M365BrokerCredential.M365BrokerCredential;
using Registry = Ghcp.Features.AccountRegistry.AccountRegistry;

namespace Ghcp.Features.DashboardM365;

/// <summary>Route application logic for the M365 dashboard API (Goal 0019c).</summary>
public sealed class DashboardM365Handler
{
    private const int ProbeErrorLimit = 400;

    private readonly AccountRegistryAccessor _accounts;
    private readonly AccountRuntimeTable _table;
    private readonly IReadOnlyList<IM365TokenBroker> _brokers;
    private readonly TimeProvider _timeProvider;
    private readonly GhcpRuntimeOptions _options;

    public DashboardM365Handler(
        AccountRegistryAccessor accounts,
        AccountRuntimeTable table,
        IEnumerable<IM365TokenBroker> brokers,
        TimeProvider timeProvider,
        GhcpRuntimeOptions options)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(brokers);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        _accounts = accounts;
        _table = table;
        _brokers = [.. brokers];
        _timeProvider = timeProvider;
        _options = options;
    }

    public bool IsAvailable => _accounts.Current is not null;

    public DashboardM365Response BuildState() =>
        DashboardM365Projection.Build(_accounts.Current, _table, _options, _timeProvider.GetUtcNow());

    public async Task<DashboardM365ProbeResponse> ProbeAsync(CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (_brokers.Count == 0)
        {
            return new DashboardM365ProbeResponse
            {
                SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
                GeneratedAt = DashboardEnvelope.FormatTimestamp(now),
                PlatformSupported = true,
                HelperAvailable = false,
                FailedStep = "helper",
            };
        }

        if (!_brokers.Any(static broker => broker.PlatformSupported))
        {
            return new DashboardM365ProbeResponse
            {
                SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
                GeneratedAt = DashboardEnvelope.FormatTimestamp(now),
                PlatformSupported = false,
                HelperAvailable = false,
                FailedStep = "platform",
            };
        }

        using Credential credential = CreateCredential(new M365BrokerOptions(GetAuthBackends()));
        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> accounts = await credential
            .AccountsAsync(cancellationToken)
            .ConfigureAwait(false);
        if (accounts.Failure is { } failure)
        {
            return new DashboardM365ProbeResponse
            {
                SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
                GeneratedAt = DashboardEnvelope.FormatTimestamp(now),
                PlatformSupported = true,
                HelperAvailable = true,
                FailedStep = "accounts",
                Error = Bound(failure.Cause),
            };
        }

        IReadOnlyList<M365BrokerAccount> listed = accounts.Value ?? [];
        return new DashboardM365ProbeResponse
        {
            SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
            GeneratedAt = DashboardEnvelope.FormatTimestamp(now),
            PlatformSupported = true,
            HelperAvailable = true,
            AccountCount = listed.Count,
            Accounts = listed
                .Select(static account => new DashboardM365Account
                {
                    Upn = account.Username,
                    HomeAccountId = account.HomeAccountId,
                    Environment = account.Environment,
                })
                .ToList(),
        };
    }

    public async Task<DashboardM365SignInResponse> SignInAsync(
        string? upn,
        CancellationToken cancellationToken = default)
    {
        M365BrokerOptions options = new(GetAuthBackends(), Upn: upn);
        using Credential credential = CreateCredential(options);
        M365BrokerResult<M365BrokerToken> result = await credential
            .SignInAsync(cancellationToken)
            .ConfigureAwait(false);
        if (result.Failure is { } failure)
        {
            throw new AccountManagementException(Bound(failure.Cause), 502);
        }

        M365BrokerToken token = result.Value!;
        return new DashboardM365SignInResponse
        {
            SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
            GeneratedAt = DashboardEnvelope.FormatTimestamp(_timeProvider.GetUtcNow()),
            Account = new DashboardM365Account
            {
                Upn = token.Username ?? upn ?? string.Empty,
                HomeAccountId = token.HomeAccountId ?? string.Empty,
                Environment = token.Environment ?? token.Tenant ?? string.Empty,
            },
        };
    }

    public async Task<DashboardM365Response> RegisterAsync(
        M365TargetInput input,
        CancellationToken cancellationToken = default)
    {
        Registry registry = RequireRegistry();
        await registry.RegisterM365TargetAsync(input, cancellationToken).ConfigureAwait(false);
        return BuildState();
    }

    public async Task<DashboardM365Response> ConfigureAccountAsync(
        bool accountSpecified,
        string? account,
        CancellationToken cancellationToken = default)
    {
        Registry registry = RequireRegistry();
        await registry.ConfigureM365TargetAsync(
            new M365TargetInput { AccountSpecified = accountSpecified, Account = account },
            cancellationToken).ConfigureAwait(false);
        return BuildState();
    }

    public async Task<DashboardM365Response> ConfigureHostnameAsync(
        string hostname,
        CancellationToken cancellationToken = default)
    {
        Registry registry = RequireRegistry();
        await registry.ConfigureM365TargetAsync(M365TargetInput.ForHostname(hostname), cancellationToken)
            .ConfigureAwait(false);
        return BuildState();
    }

    public async Task<DashboardM365Response> ConfigureEndpointAsync(
        string endpoint,
        IReadOnlyList<string>? endpoints,
        CancellationToken cancellationToken = default)
    {
        Registry registry = RequireRegistry();
        await registry.ConfigureM365TargetAsync(
            M365TargetInput.ForEndpoint(endpoint, endpoints),
            cancellationToken).ConfigureAwait(false);
        return BuildState();
    }

    private Credential CreateCredential(M365BrokerOptions options) =>
        new(_brokers, options, _timeProvider);

    private IReadOnlyList<string> GetAuthBackends()
    {
        M365Config? config = _accounts.Current?.CurrentM365Config ?? _options.M365Config;
        return config?.AuthBackends ?? M365BrokerOptions.Default.AuthBackends;
    }

    private Registry RequireRegistry() =>
        _accounts.Current ?? throw new AccountManagementException(Registry.UnavailableMessage, 409);

    private static string Bound(string cause) =>
        cause.Length > ProbeErrorLimit ? cause[..ProbeErrorLimit] : cause;
}
