using System.Runtime.InteropServices;
using System.Text;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.M365Target;
using Ghcp.Kernel.GhcpVersion;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using TokenStore = Ghcp.Features.GitHubTokenStore.GitHubTokenStore;

namespace Ghcp.Features.DebugCommand;

/// <summary>
/// Collects the reference <c>debug</c> document: paths, config/credential state and a token-free M365
/// block. Read-only: it never writes config/credentials and never signs in or installs.
/// </summary>
public static class DebugCommandHandler
{
    private const int CredentialErrorLimit = 400;

    public static async Task<DebugInfo> CollectAsync(
        IServiceProvider services,
        IPlatformEnvironment environment,
        Action<string> warn,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(warn);

        IAppDataLocation location = services.GetRequiredService<IAppDataLocation>();
        IOwnerOnlyFileStore fileStore = services.GetRequiredService<IOwnerOnlyFileStore>();
        string appDirectory = location.GetAppDirectory();
        AccountManagementPaths paths = AccountManagementPaths.FromAppDirectory(appDirectory);

        GhcpOptions options = await GhcpOptionsResolver.ResolveAsync(
            new GhcpOptionInputs(),
            environment,
            fileStore,
            paths.ConfigPath,
            warn,
            cancellationToken);
        bool configExists = ConfigExists(paths.ConfigPath);
        (bool tokenExists, string? credentialError) = await ReadCredentialAsync(
            services, fileStore, paths.CredentialsPath, warn, cancellationToken);
        DebugInfo.M365Info m365 = await ReadM365Async(services, options.File.M365, cancellationToken);

        return new DebugInfo(
            GhcpVersion.Informational,
            new DebugInfo.RuntimeInfo("ghcp", GhcpVersion.Informational, RuntimeIdentity.CurrentRid),
            new DebugInfo.PathInfo(appDirectory, paths.ConfigPath, paths.CredentialsPath),
            configExists,
            credentialError,
            CredentialMigrationPending: false,
            tokenExists,
            options.File.GheDomain,
            m365);
    }

    /// <summary>A regular file with at least one non-whitespace UTF-8 character; any IO/decoding failure is false.</summary>
    internal static bool ConfigExists(string configPath)
    {
        try
        {
            if (!File.Exists(configPath))
            {
                return false;
            }

            byte[] bytes = File.ReadAllBytes(configPath);
            string text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(bytes);
            return !string.IsNullOrWhiteSpace(text);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or DecoderFallbackException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    private static async Task<(bool TokenExists, string? Error)> ReadCredentialAsync(
        IServiceProvider services,
        IOwnerOnlyFileStore fileStore,
        string credentialsPath,
        Action<string> warn,
        CancellationToken cancellationToken)
    {
        using var store = new TokenStore(fileStore, services.GetRequiredService<ICredentialProtector>());
        try
        {
            GitHubCredentialSnapshot? snapshot = await store.ReadAsync(credentialsPath, warn, cancellationToken);
            bool tokenExists = snapshot is not null
                && snapshot.Accounts.TryGetValue(snapshot.ActiveAccount, out GitHubStoredCredential? credential)
                && credential.GitHubToken.Length > 0;
            return (tokenExists, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return (false, Bound(CredentialError(exception)));
        }
    }

    private static string CredentialError(Exception exception) => exception switch
    {
        GitHubTokenStoreException { InnerException: CredentialProtectionException } => "credential could not be decrypted",
        GitHubTokenStoreException => exception.Message,
        CredentialProtectionException => "credential could not be decrypted",
        IOException or UnauthorizedAccessException or DecoderFallbackException => "credential file could not be read",
        _ => "credential could not be read",
    };

    private static string Bound(string message) =>
        message.Length <= CredentialErrorLimit ? message : message[..CredentialErrorLimit];

    private static async Task<DebugInfo.M365Info> ReadM365Async(
        IServiceProvider services,
        M365Config? config,
        CancellationToken cancellationToken)
    {
        M365BrokerOptions options = M365TargetConfiguration.BrokerOptionsFor(config);
        using M365BrokerCredential.M365BrokerCredential credential = M365BrokerCredential.M365BrokerCredential.Create(
            services, options, notice: null, stopping: cancellationToken);
        IReadOnlyList<M365BackendStatus> statuses = await credential.StatusAsync(cancellationToken);
        IReadOnlyList<M365BackendInstallState> installs = await credential.VerifyInstalledAsync(cancellationToken);

        var backends = new List<DebugInfo.M365Backend>(statuses.Count);
        for (int index = 0; index < statuses.Count; index++)
        {
            M365BackendStatus status = statuses[index];
            M365BackendInstallState install = index < installs.Count ? installs[index] : status.InstallState;
            backends.Add(new DebugInfo.M365Backend(
                status.Backend,
                Availability(status.Availability),
                status.PinnedVersion,
                new DebugInfo.M365Install(
                    InstallKind(install.Kind),
                    install.Path,
                    install.Version,
                    install.Verified,
                    install.Cause),
                status.Cause));
        }

        return new DebugInfo.M365Info(
            options.AuthBackends.ToArray(),
            credential.LastServingBackend,
            backends);
    }

    private static string Availability(M365AvailabilityKind kind) => kind switch
    {
        M365AvailabilityKind.Ready => "ready",
        M365AvailabilityKind.Installable => "installable",
        _ => "unavailable",
    };

    private static string InstallKind(M365InstallKind kind) => kind switch
    {
        M365InstallKind.NotApplicable => "notApplicable",
        M365InstallKind.NotInstalled => "notInstalled",
        M365InstallKind.Installing => "installing",
        M365InstallKind.Installed => "installed",
        _ => "failed",
    };
}
