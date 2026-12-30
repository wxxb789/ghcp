using System.CommandLine;
using System.Net;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubDeviceFlow;
using Ghcp.Features.GitHubEnterpriseDomain;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Features.StartCommand;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamProxyFromEnv;
using Ghcp.Features.UsageStatus;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using EnvProxy = Ghcp.Features.UpstreamProxyFromEnv.UpstreamProxyFromEnv;
using StartCommandRun = Ghcp.Features.StartCommand.StartCommand;

namespace Ghcp.Features.CheckUsageCommand;

/// <summary>
/// ghc-proxy's <c>check-usage</c>: read the config, resolve the origin exactly like <c>start</c> with no
/// flags, resolve the editor version, fetch <c>/copilot_internal/user</c> and print the quota summary.
/// </summary>
public static class CheckUsageCommand
{
    public static Command Create() =>
        Create(Console.Out, Console.Error, ProcessPlatformEnvironment.Instance, configureSocketsHandler: null);

    public static Command Create(TextWriter consoleOut, TextWriter consoleError) =>
        Create(consoleOut, consoleError, ProcessPlatformEnvironment.Instance, configureSocketsHandler: null);

    public static Command Create(TextWriter consoleOut, TextWriter consoleError, IPlatformEnvironment environment) =>
        Create(consoleOut, consoleError, environment, configureSocketsHandler: null);

    public static Command Create(
        TextWriter consoleOut,
        TextWriter consoleError,
        IPlatformEnvironment environment,
        Action<SocketsHttpHandler>? configureSocketsHandler)
    {
        var command = new Command("check-usage", "Show current GitHub Copilot usage/quota information.");
        command.SetAction((_, cancellationToken) => RunAsync(
            environment,
            TimeProvider.System,
            consoleOut,
            consoleError,
            primaryHandlerFactory: null,
            configureSocketsHandler,
            processLauncherOverride: null,
            cancellationToken));

        return command;
    }

    public static async Task<int> RunAsync(
        IPlatformEnvironment environment,
        TimeProvider timeProvider,
        TextWriter consoleOut,
        TextWriter consoleError,
        Func<HttpMessageHandler>? primaryHandlerFactory = null,
        Action<SocketsHttpHandler>? configureSocketsHandler = null,
        IExternalProcessLauncher? processLauncherOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(consoleOut);
        ArgumentNullException.ThrowIfNull(consoleError);

        var platformServices = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(platformServices, environment, timeProvider);

        GhcpOptions options;
        string appDirectory;
        IOwnerOnlyFileStore platformFileStore;
        try
        {
            await using ServiceProvider platform = platformServices.BuildServiceProvider();
            appDirectory = platform.GetRequiredService<IAppDataLocation>().GetAppDirectory();
            platformFileStore = platform.GetRequiredService<IOwnerOnlyFileStore>();
            options = await GhcpOptionsResolver.ResolveAsync(
                new GhcpOptionInputs(),
                environment,
                platformFileStore,
                Path.Combine(appDirectory, "config.json"),
                warning => consoleError.WriteLine("ghcp: warning: " + warning),
                cancellationToken);
        }
        catch (GhcpUsageException ex)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 2;
        }
        catch (GhcpConfigurationException ex)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 1;
        }
        catch (AppDataLocationException ex)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 1;
        }

        IWebProxy? proxy = null;
        UpstreamTrustAnchors? loadedAnchors;
        try
        {
            if (options.UpstreamProxyMode.Value == UpstreamProxyMode.Environment)
            {
                proxy = EnvProxy.Create(environment);
            }

            loadedAnchors = await UpstreamTrustAnchors.LoadAsync(
                options.ExtraCaCertsPath.Value, options.ExtraCaCertsPathLabel, cancellationToken);
        }
        catch (Exception ex) when (ex is GhcpConfigurationException or UpstreamTrustConfigurationException)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 1;
        }

        using UpstreamTrustAnchors? trustAnchors = loadedAnchors;
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services, environment, timeProvider);
        CopilotHttpClientSetup.AddUpstreamClients(
            services, primaryHandlerFactory, proxy, configureSocketsHandler, trustAnchors);
        if (processLauncherOverride is not null)
        {
            services.AddSingleton(processLauncherOverride);
        }

        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
        services.AddSingleton<GitHubTokenStore.GitHubTokenStore>();
        services.AddSingleton<GitHubDeviceFlowClient>();

        await using ServiceProvider provider = services.BuildServiceProvider();

        string editorVersion;
        GitHubTokenOrigin origin;
        GitHubEnterpriseUrls urls;
        try
        {
            GitHubStoredCredential? storedCredential = await provider
                .GetRequiredService<GitHubTokenStore.GitHubTokenStore>()
                .ReadActiveAsync(
                    GitHubTokenStore.GitHubTokenStore.CredentialsPath(appDirectory),
                    warning => consoleError.WriteLine("ghcp: warning: " + warning),
                    cancellationToken);
            var gheTarget = new GheDomainTarget();
            GheDomainApplication.Apply(
                gheTarget,
                storedCredential is not null ? storedCredential.GheDomain : options.File.GheDomain);
            Uri? baseOverride = options.GitHubBaseUrl.Source == GhcpOptionSource.Default
                ? null
                : options.GitHubBaseUrl.Value;
            Uri? apiOverride = options.GitHubApiBaseUrl.Source == GhcpOptionSource.Default
                ? null
                : options.GitHubApiBaseUrl.Value;
            urls = GitHubEnterpriseUrls.Resolve(gheTarget.GheDomain, baseOverride, apiOverride);
            var configStore = new ConfigFileStore(
                Path.Combine(appDirectory, "config.json"),
                platformFileStore,
                warning => consoleError.WriteLine("ghcp: warning: " + warning),
                provider.GetRequiredService<ILoggerFactory>().CreateLogger<ConfigFileStore>(),
                options.File);

            editorVersion = await StartCommandRun.ResolveEditorVersionAsync(
                options,
                provider,
                timeProvider,
                cancellationToken);

            origin = await StartCommandRun.ResolveOriginAsync(
                new StartCommandOptions(Host: null, Port: null, GitHubToken: null, GitHubApiBaseUrl: null),
                environment,
                urls.BaseUrl,
                urls.ApiBaseUrl,
                provider.GetRequiredService<IAppDataLocation>(),
                provider.GetRequiredService<GitHubTokenStore.GitHubTokenStore>(),
                provider.GetRequiredService<GitHubDeviceFlowClient>(),
                consoleOut,
                consoleError,
                cancellationToken,
                new LegacyOriginGhe(gheTarget.GheDomain, configStore));
        }
        catch (Exception ex) when (ex is AppDataLocationException or StartOriginUsageException)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 2;
        }
        catch (GheDomainException ex)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 1;
        }
        catch (Exception ex)
            when (ex is GitHubDeviceFlowException or GitHubTokenStoreException
                or ConfigFileStoreException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 1;
        }

        var dispatcher = new UpstreamDispatcher(
            provider.GetRequiredService<IHttpClientFactory>(),
            EditorVersionSource.Lazy(() => editorVersion));
        var usageClient = new CopilotUsageClient(dispatcher, urls.ApiBaseUrl, origin.Token);

        try
        {
            using HttpResponseMessage response = await usageClient.GetAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                consoleError.WriteLine($"Failed to fetch Copilot usage: HTTP {(int)response.StatusCode}");
                return 1;
            }

            byte[] body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            if (!CopilotUsage.TryParse(body, out CopilotUsage? usage))
            {
                consoleError.WriteLine("Failed to fetch Copilot usage: the usage response is not valid");
                return 1;
            }

            CheckUsageReport.Write(usage!, consoleOut);
            return 0;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            consoleError.WriteLine("Failed to fetch Copilot usage: " + ex.Message);
            return 1;
        }
    }
}
