using System.Text.Json.Nodes;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubDeviceFlow;
using Ghcp.Features.GitHubEnterpriseDomain;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Platform;

namespace Ghcp.Features.StartCommand;

public static partial class StartCommand
{
    public static async Task<GitHubTokenOrigin> ResolveOriginAsync(
        StartCommandOptions requested,
        IPlatformEnvironment environment,
        Uri githubBaseUrl,
        Uri githubApiBaseUrl,
        IAppDataLocation appDataLocation,
        GitHubTokenStore.GitHubTokenStore tokenStore,
        GitHubDeviceFlowClient deviceFlow,
        TextWriter consoleOut,
        TextWriter consoleError,
        CancellationToken cancellationToken,
        LegacyOriginGhe? ghe = null)
    {
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(appDataLocation);
        ArgumentNullException.ThrowIfNull(tokenStore);
        ArgumentNullException.ThrowIfNull(deviceFlow);
        ArgumentNullException.ThrowIfNull(consoleOut);
        ArgumentNullException.ThrowIfNull(consoleError);

        if (!string.IsNullOrWhiteSpace(requested.GitHubToken))
        {
            string flagToken = requested.GitHubToken.Trim();
            if (requested.ShowToken)
            {
                consoleOut.WriteLine($"GitHub token: {flagToken}");
            }

            return new GitHubTokenOrigin(flagToken, null, GhcpOptionSource.CommandLine);
        }

        string? envToken = environment.GetVariable(GhcpEnvironment.GitHubToken);
        if (!string.IsNullOrWhiteSpace(envToken))
        {
            string trimmedEnvToken = envToken.Trim();
            if (requested.ShowToken)
            {
                consoleOut.WriteLine($"GitHub token: {trimmedEnvToken}");
            }

            return new GitHubTokenOrigin(trimmedEnvToken, null, GhcpOptionSource.Environment);
        }

        string credentialsPath = GitHubTokenStore.GitHubTokenStore.CredentialsPath(appDataLocation.GetAppDirectory());
        GitHubStoredCredential? stored = await tokenStore.ReadActiveAsync(
            credentialsPath,
            warning => consoleError.WriteLine("ghcp: warning: " + warning),
            cancellationToken);

        if (stored is not null)
        {
            bool domainChanged = ghe is not null && !SameDomain(stored.GheDomain, ghe.EffectiveDomain);
            if (domainChanged)
            {
                consoleError.WriteLine(
                    "ghcp: warning: GHE domain changed — cached token is for a different GitHub instance. Re-authenticating...");
            }
            else
            {
                try
                {
                    GitHubUserIdentity identity = await deviceFlow.GetUserAsync(
                        githubApiBaseUrl,
                        stored.GitHubToken,
                        cancellationToken);
                    if (requested.ShowToken)
                    {
                        consoleOut.WriteLine($"GitHub token: {stored.GitHubToken}");
                    }

                    return new GitHubTokenOrigin(stored.GitHubToken, identity.Login, GhcpOptionSource.Store);
                }
                catch (GitHubDeviceFlowException ex) when (ex.IsAuthError)
                {
                    consoleError.WriteLine("ghcp: warning: stored GitHub token was rejected; starting device authorization.");
                }
            }
        }

        if (!environment.IsInteractiveTerminal)
        {
            throw new StartOriginUsageException(
                "no GitHub token: pass --github-token, set " + GhcpEnvironment.GitHubToken
                + ", or run `ghcp auth` (stdin and stderr are redirected)");
        }

        (string authorizedToken, GitHubUserIdentity authorizedIdentity) = await deviceFlow.AuthorizeAsync(
            githubBaseUrl,
            githubApiBaseUrl,
            requested.OpenBrowser,
            requested.ShowToken,
            consoleOut,
            consoleError,
            cancellationToken);

        await tokenStore.SaveAccountAsync(
            credentialsPath,
            accountName: null,
            authorizedToken,
            gheDomain: ghe?.EffectiveDomain,
            warning => consoleError.WriteLine("ghcp: warning: " + warning),
            cancellationToken);
        if (ghe?.ConfigStore is { } configStore)
        {
            JsonNode? value = ghe.EffectiveDomain is null ? null : JsonValue.Create(ghe.EffectiveDomain);
            await configStore.WriteFieldAsync("gheDomain", value, failOnReadError: false, cancellationToken);
        }

        return new GitHubTokenOrigin(authorizedToken, authorizedIdentity.Login, GhcpOptionSource.DeviceFlow);
    }

    private static bool SameDomain(string? left, string? right) =>
        string.Equals(
            string.IsNullOrEmpty(left) ? null : left,
            string.IsNullOrEmpty(right) ? null : right,
            StringComparison.Ordinal);

    private sealed record LegacyStartResolved(
        GitHubTokenOrigin Origin,
        Uri GitHubBaseUrl,
        Uri GitHubApiBaseUrl,
        string AccountType,
        string? GheDomain,
        string? RuntimeAccountName,
        LegacyAccountMigration? Migration,
        ConfigFileStore? ConfigStore);

    private static async Task<LegacyStartResolved> ResolveLegacyStartAsync(
        StartCommandOptions requested,
        IPlatformEnvironment environment,
        GhcpOptions options,
        IAppDataLocation appDataLocation,
        GitHubTokenStore.GitHubTokenStore tokenStore,
        GitHubDeviceFlowClient deviceFlow,
        ConfigFileStore configStore,
        AccountManagementPaths paths,
        TextWriter consoleOut,
        TextWriter consoleError,
        CancellationToken cancellationToken)
    {
        bool tokenOverride = !string.IsNullOrWhiteSpace(requested.GitHubToken)
            || !string.IsNullOrWhiteSpace(environment.GetVariable(GhcpEnvironment.GitHubToken));
        bool gheFlag = requested.GheDomain is not null;
        Uri? baseOverride = options.GitHubBaseUrl.Source == GhcpOptionSource.Default
            ? null
            : options.GitHubBaseUrl.Value;
        Uri? apiOverride = options.GitHubApiBaseUrl.Source == GhcpOptionSource.Default
            ? null
            : options.GitHubApiBaseUrl.Value;
        CopilotAccountType parsedAccountType =
            CopilotAccountTypeDefaults.ParseOrDefault(options.AccountType.Value, onInvalidWarning: null);

        string? effectiveDomain;
        LegacyAccountMigration? migration = null;
        string? runtimeAccountName = null;
        if (tokenOverride || gheFlag)
        {
            consoleError.WriteLine("ghcp: warning: " + LegacyAccountMigration.OverrideWarning);
            var target = new GheDomainTarget { AccountType = ToGheAccountType(parsedAccountType) };
            GheDomainApplication.Apply(target, options.File.GheDomain, requested.GheDomain);
            effectiveDomain = target.GheDomain;
            parsedAccountType = FromGheAccountType(target.AccountType);
        }
        else
        {
            GitHubCredentialSnapshot? stored = await tokenStore.ReadAsync(
                paths.CredentialsPath,
                warning => consoleError.WriteLine("ghcp: warning: " + warning),
                cancellationToken);
            LegacyAccountMigrationDecision decision =
                LegacyAccountMigration.Decide(stored, options.File.GheDomain);
            if (decision.UnavailableWarning is { } warning)
            {
                consoleError.WriteLine("ghcp: warning: " + warning);
            }
            else
            {
                migration = decision.Migration;
                runtimeAccountName = decision.Migration?.AccountName;
            }

            var target = new GheDomainTarget { AccountType = ToGheAccountType(parsedAccountType) };
            GheDomainApplication.Apply(target, decision.EffectiveDomain);
            effectiveDomain = target.GheDomain;
            parsedAccountType = FromGheAccountType(target.AccountType);
        }

        GitHubEnterpriseUrls urls = GitHubEnterpriseUrls.Resolve(effectiveDomain, baseOverride, apiOverride);
        GitHubTokenOrigin origin = await ResolveOriginAsync(
            requested,
            environment,
            urls.BaseUrl,
            urls.ApiBaseUrl,
            appDataLocation,
            tokenStore,
            deviceFlow,
            consoleOut,
            consoleError,
            cancellationToken,
            new LegacyOriginGhe(effectiveDomain, configStore));

        if (migration is not null)
        {
            GitHubCredentialSnapshot? credentialsAfterSetup = await tokenStore.ReadAsync(
                paths.CredentialsPath,
                warning => consoleError.WriteLine("ghcp: warning: " + warning),
                cancellationToken);
            LegacyAccountMigration validated =
                LegacyAccountMigration.ValidateAfterSetup(migration, credentialsAfterSetup);
            migration = validated;
            runtimeAccountName = validated.AccountName;
        }

        return new LegacyStartResolved(
            origin,
            urls.BaseUrl,
            urls.ApiBaseUrl,
            AccountTypeName(parsedAccountType),
            effectiveDomain,
            runtimeAccountName,
            migration,
            configStore);
    }

    private static GheAccountType ToGheAccountType(CopilotAccountType accountType) => accountType switch
    {
        CopilotAccountType.Business => GheAccountType.Business,
        CopilotAccountType.Enterprise => GheAccountType.Enterprise,
        _ => GheAccountType.Individual,
    };

    private static CopilotAccountType FromGheAccountType(GheAccountType accountType) => accountType switch
    {
        GheAccountType.Business => CopilotAccountType.Business,
        GheAccountType.Enterprise => CopilotAccountType.Enterprise,
        _ => CopilotAccountType.Individual,
    };

    private static string AccountTypeName(CopilotAccountType accountType) => accountType switch
    {
        CopilotAccountType.Business => "business",
        CopilotAccountType.Enterprise => "enterprise",
        _ => "individual",
    };
}
