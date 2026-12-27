using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Platform;

namespace Ghcp.Features.AccountRegistry;

/// <summary>
/// The legacy single-account startup migration (<c>src/start.ts:81-98,363-435</c>): exactly one
/// stored GitHub account is aliased as the default routed account with the dedicated
/// <c>default-account.localhost</c> hostname.
/// </summary>
public sealed record LegacyAccountMigration(string AccountName, CompiledAccountRouting Routing)
{
    public const string DefaultAccountHostname = "default-account.localhost";

    public const string MultipleAccountsPrepareMessage =
        "Legacy Dashboard migration requires exactly one stored GitHub account.";

    public const string MultipleAccountsWarning =
        "Dashboard named-account migration is unavailable because credentials.json contains multiple accounts without accountRouting. Configure accountRouting explicitly before enabling hostname routing.";

    public const string IncompatibleNameWarning =
        "Dashboard named-account migration is unavailable because the active legacy account name is not routing-compatible.";

    public const string OverrideWarning =
        "Dashboard named-account migration is unavailable while a process-wide GitHub token or GHE tenant override is active.";

    public const string RequiresPersistedCredentialMessage =
        "Legacy account migration requires a persisted GitHub credential.";

    public const string ActiveAccountChangedMessage =
        "The active legacy account changed while Dashboard migration was being prepared.";

    public static LegacyAccountMigration Prepare(string activeAccount, IReadOnlyCollection<string> accountNames)
    {
        ArgumentNullException.ThrowIfNull(activeAccount);
        ArgumentNullException.ThrowIfNull(accountNames);

        if (accountNames.Count != 1)
        {
            throw new InvalidOperationException(MultipleAccountsPrepareMessage);
        }

        if (!AccountRoutingName.TryNormalize(activeAccount, out string accountName, out string? error))
        {
            throw new InvalidOperationException(error);
        }

        var config = new AccountRoutingConfig(
            "localhost",
            accountName,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [DefaultAccountHostname] = accountName,
            });
        CompiledAccountRouting routing = AccountRoutingCompiler.Compile(config, accountNames);
        return new LegacyAccountMigration(accountName, routing);
    }

    /// <summary>
    /// Chooses the credential-first effective GHE domain and either prepares migration or returns
    /// the warning that keeps the process in legacy active-account mode.
    /// </summary>
    public static LegacyAccountMigrationDecision Decide(
        GitHubCredentialSnapshot? storedCredentials,
        string? configuredGheDomain)
    {
        string? effectiveDomain = storedCredentials is null
            ? configuredGheDomain
            : storedCredentials.Accounts[storedCredentials.ActiveAccount].GheDomain;
        string activeAccount = storedCredentials?.ActiveAccount ?? GitHubAccountName.Default;
        IReadOnlyCollection<string> accountNames = storedCredentials is null
            ? [GitHubAccountName.Default]
            : [.. storedCredentials.Accounts.Keys];
        try
        {
            return new LegacyAccountMigrationDecision(effectiveDomain, Prepare(activeAccount, accountNames), null);
        }
        catch (InvalidOperationException)
        {
            string warning = storedCredentials is not null && storedCredentials.Accounts.Count != 1
                ? MultipleAccountsWarning
                : IncompatibleNameWarning;
            return new LegacyAccountMigrationDecision(effectiveDomain, null, warning);
        }
    }

    /// <summary>
    /// Re-reads the store after legacy setup: the migration requires a persisted credential and the
    /// active account must not have changed while migration was being prepared.
    /// </summary>
    public static LegacyAccountMigration ValidateAfterSetup(
        LegacyAccountMigration initial,
        GitHubCredentialSnapshot? credentialsAfterSetup)
    {
        ArgumentNullException.ThrowIfNull(initial);

        if (credentialsAfterSetup is null)
        {
            throw new InvalidOperationException(RequiresPersistedCredentialMessage);
        }

        LegacyAccountMigration current = Prepare(
            credentialsAfterSetup.ActiveAccount,
            [.. credentialsAfterSetup.Accounts.Keys]);
        if (!string.Equals(current.AccountName, initial.AccountName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(ActiveAccountChangedMessage);
        }

        return current;
    }

    public static async Task<AccountRegistry> BootstrapAsync(
        LegacyAccountMigration migration,
        AccountRuntime runtime,
        AccountRuntimeTable table,
        AccountManagementPaths paths,
        IOwnerOnlyFileStore fileStore,
        IProcessLiveness processLiveness,
        ConfigFileStore configStore,
        GitHubTokenStore.GitHubTokenStore tokenStore,
        Action<string>? warn,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(migration);
        ArgumentNullException.ThrowIfNull(runtime);

        var registry = new AccountRegistry(
            migration.Routing,
            routingEnabled: false,
            [runtime],
            paths,
            fileStore,
            processLiveness,
            configStore,
            tokenStore,
            warn,
            applyRuntime: (routing, runtimes) => table.Configure(routing, runtimes),
            refreshCleanups: AccountRegistry.CreateRefreshCleanups([runtime]));
        await registry.BootstrapRoutingAsync(DefaultAccountHostname, table, cancellationToken);
        return registry;
    }
}
