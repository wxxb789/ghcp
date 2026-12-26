using System.CommandLine;
using System.Net;
using System.Text.Json.Nodes;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubDeviceFlow;
using Ghcp.Features.GitHubEnterpriseDomain;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using EnvProxy = Ghcp.Features.UpstreamProxyFromEnv.UpstreamProxyFromEnv;

namespace Ghcp.Features.AuthCommand;

public static class AuthCommand
{
    public static Command Create(
        TextWriter consoleOut,
        TextWriter consoleError,
        IPlatformEnvironment environment,
        Action<SocketsHttpHandler>? configureSocketsHandler)
    {
        var account = new Option<string?>("--account")
        {
            Description = "Named account to store in credentials.json.",
        };

        var showToken = new Option<bool>("--show-token")
        {
            Description = "Print the GitHub token to the console (unsafe for shared terminals).",
        };

        var openBrowser = new Option<bool>("--open-browser")
        {
            Description = "Open the verification URL in the default browser.",
        };

        var githubBaseUrl = new Option<string?>("--github-base-url")
        {
            Description = "GitHub web base URL; https unless the host is loopback.",
        };

        var githubApiBaseUrl = new Option<string?>("--github-api-base-url")
        {
            Description = "GitHub API base URL; https unless the host is loopback.",
        };

        var verbose = new Option<bool>("--verbose", "-v")
        {
            Description = "Debug logging and one line per resolved option.",
        };

        var gheDomain = new Option<string?>("--ghe-domain", "--ghe")
        {
            Description = "Company GHE domain for GitHub Enterprise Cloud (e.g. company.ghe.com).",
        };

        var command = new Command("auth", "Authenticate with GitHub via device flow and save credentials.");
        command.Options.Add(account);
        command.Options.Add(showToken);
        command.Options.Add(openBrowser);
        command.Options.Add(githubBaseUrl);
        command.Options.Add(githubApiBaseUrl);
        command.Options.Add(verbose);
        command.Options.Add(gheDomain);

        command.SetAction((parseResult, cancellationToken) => RunAsync(
            new AuthCommandOptions(
                parseResult.GetValue(account),
                parseResult.GetValue(showToken),
                parseResult.GetValue(openBrowser),
                parseResult.GetValue(githubBaseUrl),
                parseResult.GetValue(githubApiBaseUrl),
                parseResult.GetValue(verbose),
                parseResult.GetValue(gheDomain)),
            environment,
            TimeProvider.System,
            consoleOut,
            consoleError,
            primaryHandlerFactory: null,
            processLauncherOverride: null,
            loggerFactoryOverride: null,
            cancellationToken: cancellationToken,
            configureSocketsHandler: configureSocketsHandler));

        return command;
    }

    public static async Task<int> RunAsync(
        AuthCommandOptions requested,
        IPlatformEnvironment environment,
        TimeProvider timeProvider,
        TextWriter consoleOut,
        TextWriter consoleError,
        Func<HttpMessageHandler>? primaryHandlerFactory = null,
        IExternalProcessLauncher? processLauncherOverride = null,
        ILoggerFactory? loggerFactoryOverride = null,
        Action<SocketsHttpHandler>? configureSocketsHandler = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(consoleOut);
        ArgumentNullException.ThrowIfNull(consoleError);

        string? normalizedAccount = null;
        if (requested.Account is not null)
        {
            if (!GitHubAccountName.TryNormalize(requested.Account, out string valid, out string? nameError))
            {
                consoleError.WriteLine("ghcp: " + nameError);
                return 2;
            }

            normalizedAccount = valid;
        }

        if (requested.GheDomain is { Length: > 0 } gheValue)
        {
            try
            {
                GheDomainNormalizer.Normalize(gheValue);
            }
            catch (GheDomainException ex)
            {
                consoleError.WriteLine("ghcp: " + ex.Message);
                return 2;
            }
        }

        GhcpOptions options;
        string credentialsPath;
        string appDirectory;
        IOwnerOnlyFileStore platformFileStore;
        IWebProxy? proxy = null;
        UpstreamTrustAnchors? loadedAnchors;
        try
        {
            var platformServices = new ServiceCollection();
            PlatformRegistration.AddGhcpPlatform(platformServices, environment, timeProvider);
            await using ServiceProvider platform = platformServices.BuildServiceProvider();

            appDirectory = platform.GetRequiredService<IAppDataLocation>().GetAppDirectory();
            platformFileStore = platform.GetRequiredService<IOwnerOnlyFileStore>();
            credentialsPath = GitHubTokenStore.GitHubTokenStore.CredentialsPath(appDirectory);

            options = await GhcpOptionsResolver.ResolveAsync(
                new GhcpOptionInputs
                {
                    Verbose = requested.Verbose,
                    GitHubApiBaseUrl = requested.GitHubApiBaseUrl,
                    GitHubBaseUrl = requested.GitHubBaseUrl,
                },
                environment,
                platformFileStore,
                Path.Combine(appDirectory, "config.json"),
                warning => consoleError.WriteLine("ghcp: warning: " + warning),
                cancellationToken);

            // The resolved upstream mode is one setting for every named GitHub client. `auth` has no
            // --proxy-env flag, so only GHCP_USE_ENV_PROXY can turn it on.
            if (options.UpstreamProxyMode.Value == UpstreamProxyMode.Environment)
            {
                proxy = EnvProxy.Create(environment);
            }

            loadedAnchors = await UpstreamTrustAnchors.LoadAsync(
                options.ExtraCaCertsPath.Value, options.ExtraCaCertsPathLabel, cancellationToken);
        }
        catch (GhcpUsageException ex)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 2;
        }
        catch (Exception ex) when (ex is GhcpConfigurationException or UpstreamTrustConfigurationException)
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

        using UpstreamTrustAnchors? trustAnchors = loadedAnchors;
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services, environment, timeProvider);
        if (processLauncherOverride is not null)
        {
            services.AddSingleton(processLauncherOverride);
        }

        if (loggerFactoryOverride is not null)
        {
            services.AddSingleton(loggerFactoryOverride);
            services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        }
        else
        {
            services.AddLogging(logging => logging.SetMinimumLevel(
                requested.Verbose ? LogLevel.Debug : LogLevel.Warning));
        }

        services.AddSingleton<GitHubTokenStore.GitHubTokenStore>();
        services.AddSingleton<GitHubDeviceFlowClient>();

        await using ServiceProvider provider = BuildUpstreamProvider(
            services, primaryHandlerFactory, proxy, configureSocketsHandler, trustAnchors);
        if (options.Verbose.Value)
        {
            GhcpOptionsDump.Write(options, gitHubTokenPresent: false, GhcpOptionSource.Default, consoleError);
        }

        GitHubDeviceFlowClient deviceFlow = provider.GetRequiredService<GitHubDeviceFlowClient>();
        GitHubTokenStore.GitHubTokenStore store = provider.GetRequiredService<GitHubTokenStore.GitHubTokenStore>();

        try
        {
            GitHubCredentialSnapshot? storedCredentials = await store.ReadAsync(
                credentialsPath,
                warning => consoleError.WriteLine("ghcp: warning: " + warning),
                cancellationToken);
            GitHubStoredCredential? storedAccount = normalizedAccount is not null
                ? storedCredentials is not null
                    && storedCredentials.Accounts.TryGetValue(normalizedAccount, out GitHubStoredCredential? selected)
                    ? selected
                    : null
                : storedCredentials is null
                    ? null
                    : storedCredentials.Accounts[storedCredentials.ActiveAccount];
            string? configuredDomain = storedCredentials is not null
                ? storedAccount?.GheDomain
                : options.File.GheDomain;
            var gheTarget = new GheDomainTarget();
            Uri? baseOverride = options.GitHubBaseUrl.Source == GhcpOptionSource.Default
                ? null
                : options.GitHubBaseUrl.Value;
            Uri? apiOverride = options.GitHubApiBaseUrl.Source == GhcpOptionSource.Default
                ? null
                : options.GitHubApiBaseUrl.Value;
            GheDomainApplication.Apply(gheTarget, configuredDomain, requested.GheDomain);
            GitHubEnterpriseUrls urls =
                GitHubEnterpriseUrls.Resolve(gheTarget.GheDomain, baseOverride, apiOverride);

            (string token, GitHubUserIdentity identity) = await deviceFlow.AuthorizeAsync(
                urls.BaseUrl,
                urls.ApiBaseUrl,
                requested.OpenBrowser,
                requested.ShowToken,
                consoleOut,
                consoleError,
                cancellationToken);

            await store.SaveAccountAsync(
                credentialsPath,
                normalizedAccount,
                token,
                gheDomain: gheTarget.GheDomain,
                warning => consoleError.WriteLine("ghcp: warning: " + warning),
                cancellationToken);

            if (normalizedAccount is null)
            {
                var configStore = new ConfigFileStore(
                    Path.Combine(appDirectory, "config.json"),
                    platformFileStore,
                    warning => consoleError.WriteLine("ghcp: warning: " + warning),
                    provider.GetRequiredService<ILoggerFactory>().CreateLogger<ConfigFileStore>(),
                    options.File);
                JsonNode? value = gheTarget.GheDomain is null ? null : JsonValue.Create(gheTarget.GheDomain);
                await configStore.WriteFieldAsync("gheDomain", value, failOnReadError: false, cancellationToken);
            }

            string label = normalizedAccount is null
                ? $"GitHub credential for {identity.Login} written to credentials.json."
                : $"GitHub credential for account \"{normalizedAccount}\" ({identity.Login}) written to credentials.json.";
            consoleOut.WriteLine(label);
            return 0;
        }
        catch (GheDomainException ex)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 1;
        }
        catch (Exception ex) when (ex is GitHubDeviceFlowException or GitHubTokenStoreException or ConfigFileStoreException or IOException or UnauthorizedAccessException)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 1;
        }
    }

    internal static ServiceProvider BuildUpstreamProvider(
        IServiceCollection services,
        Func<HttpMessageHandler>? primaryHandlerFactory,
        IWebProxy? proxy,
        Action<SocketsHttpHandler>? configureSocketsHandler,
        UpstreamTrustAnchors? trustAnchors)
    {
        CopilotHttpClientSetup.AddUpstreamClients(
            services, primaryHandlerFactory, proxy, configureSocketsHandler, trustAnchors);
        return services.BuildServiceProvider();
    }
}
