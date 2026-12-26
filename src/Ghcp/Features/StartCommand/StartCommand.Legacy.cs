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
