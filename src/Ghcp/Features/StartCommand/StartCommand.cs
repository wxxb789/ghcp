using System.CommandLine;
using System.Net;
using System.Net.Sockets;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubDeviceFlow;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamProxyFromEnv;
using Ghcp.Hosting;
using Ghcp.Kernel.GhcpVersion;
using Ghcp.Platform;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using EnvProxy = Ghcp.Features.UpstreamProxyFromEnv.UpstreamProxyFromEnv;

namespace Ghcp.Features.StartCommand;

public static class StartCommand
{
    public static Command Create(
        TextWriter consoleOut,
        TextWriter consoleError,
        IPlatformEnvironment environment,
        Action<SocketsHttpHandler>? configureSocketsHandler,
        ILogger? configurationLogger = null,
        TimeProvider? timeProvider = null,
        TextWriter? approvalError = null)
    {
        var host = new Option<string?>("--host")
        {
            Description = $"Interface to bind (default {GhcpRuntimeOptions.DefaultHost}).",
        };

        var port = new Option<string?>("--port", "-p")
        {
            Description = $"Port to bind (default {GhcpRuntimeOptions.DefaultPort}); validated by the handler.",
        };

        var githubToken = new Option<string?>("--github-token", "-g")
        {
            Description = "GitHub token for the Copilot token exchange.",
        };

        var githubApiBaseUrl = new Option<string?>("--github-api-base-url")
        {
            Description = "GitHub API base URL; https unless the host is loopback.",
        };

        var githubBaseUrl = new Option<string?>("--github-base-url")
        {
            Description = "GitHub web base URL for device flow; https unless the host is loopback.",
        };

        var accountType = new Option<string?>("--account-type", "-a")
        {
            Description = "Copilot account type fallback: individual, business, or enterprise.",
        };

        var verbose = new Option<bool>("--verbose", "-v")
        {
            Description = "Debug logging and one line per resolved option.",
        };

        var proxyEnv = new Option<bool>("--proxy-env")
        {
            Description = "Use the per-URL HTTP(S) proxy from the environment for upstream requests.",
        };

        var showToken = new Option<bool>("--show-token")
        {
            Description = "Print GitHub and Copilot tokens to the console (unsafe for shared terminals).",
        };

        var openBrowser = new Option<bool>("--open-browser")
        {
            Description = "Open the verification URL in the default browser if device flow runs.",
        };

        var upstreamTimeout = new Option<string?>("--upstream-timeout")
        {
            Description = "Total upstream request timeout in seconds (default 1800; 0 disables it).",
        };

        var idleTimeout = new Option<string?>("--idle-timeout")
        {
            Description = "Connection keep-alive timeout in seconds (default 120; 0 disables it; maximum 255).",
        };

        var queueConcurrency = new Option<string?>("--upstream-queue-concurrency")
        {
            Description = "Maximum concurrent Copilot upstream requests (default 10).",
        };

        var queueRetries = new Option<string?>("--upstream-queue-retries")
        {
            Description = "Maximum retries for transient upstream failures (0–2, default 1).",
        };

        var recoveryBudget = new Option<string?>("--upstream-recovery-budget")
        {
            Description = "Recovery budget in seconds after the first retryable outcome (1–120, default 60).",
        };

        var queueBaseDelay = new Option<string?>("--upstream-queue-base-delay")
        {
            Description = "Base retry backoff in seconds when Retry-After is absent (default 2).",
        };

        var queueMaxDelay = new Option<string?>("--upstream-queue-max-delay")
        {
            Description = "Maximum retry backoff in seconds when Retry-After is absent (default 60).",
        };

        var rateLimit = new Option<string?>("--rate-limit", "-r")
        {
            Description = "Minimum interval between guarded requests in seconds (0 disables it).",
        };

        var wait = new Option<bool>("--wait", "-w")
        {
            Description = "Wait instead of rejecting requests that exceed --rate-limit.",
        };

        var manual = new Option<bool>("--manual")
        {
            Description = "Ask for approval of guarded requests.",
        };

        var command = new Command("start", "Start the local proxy.");
        command.Options.Add(host);
        command.Options.Add(port);
        command.Options.Add(githubToken);
        command.Options.Add(githubApiBaseUrl);
        command.Options.Add(githubBaseUrl);
        command.Options.Add(accountType);
        command.Options.Add(verbose);
        command.Options.Add(proxyEnv);
        command.Options.Add(showToken);
        command.Options.Add(openBrowser);
        command.Options.Add(upstreamTimeout);
        command.Options.Add(idleTimeout);
        command.Options.Add(queueConcurrency);
        command.Options.Add(queueRetries);
        command.Options.Add(recoveryBudget);
        command.Options.Add(queueBaseDelay);
        command.Options.Add(queueMaxDelay);
        command.Options.Add(rateLimit);
        command.Options.Add(wait);
        command.Options.Add(manual);

        command.SetAction((parseResult, cancellationToken) => RunAsync(
            new StartCommandOptions(
                parseResult.GetValue(host),
                parseResult.GetValue(port),
                parseResult.GetValue(githubToken),
                parseResult.GetValue(githubApiBaseUrl),
                parseResult.GetValue(githubBaseUrl),
                parseResult.GetValue(accountType),
                parseResult.GetValue(showToken),
                parseResult.GetValue(openBrowser),
                parseResult.GetValue(verbose),
                parseResult.GetValue(proxyEnv))
            {
                ConfigureSocketsHandler = configureSocketsHandler,
                UpstreamTimeoutSeconds = parseResult.GetValue(upstreamTimeout),
                IdleTimeoutSeconds = parseResult.GetValue(idleTimeout),
                UpstreamQueueConcurrency = parseResult.GetValue(queueConcurrency),
                UpstreamQueueMaxRetries = parseResult.GetValue(queueRetries),
                UpstreamRecoveryBudgetSeconds = parseResult.GetValue(recoveryBudget),
                UpstreamQueueBaseDelaySeconds = parseResult.GetValue(queueBaseDelay),
                UpstreamQueueMaxDelaySeconds = parseResult.GetValue(queueMaxDelay),
                RateLimitSeconds = parseResult.GetValue(rateLimit),
                Wait = parseResult.GetValue(wait),
                Manual = parseResult.GetValue(manual),
            },
            environment,
            timeProvider ?? TimeProvider.System,
            consoleOut,
            consoleError,
            cancellationToken,
            configurationLogger: configurationLogger,
            approvalError: approvalError));

        return command;
    }

    public static async Task<int> RunAsync(
        StartCommandOptions requested,
        IPlatformEnvironment environment,
        TimeProvider timeProvider,
        TextWriter consoleOut,
        TextWriter consoleError,
        CancellationToken cancellationToken,
        Func<HttpMessageHandler>? bootstrapPrimaryHandlerFactory = null,
        ILogger? configurationLogger = null,
        TextWriter? approvalError = null)
    {
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(environment);

        GhcpOptions options;
        try
        {
            var platformServices = new ServiceCollection();
            PlatformRegistration.AddGhcpPlatform(platformServices, environment, timeProvider);
            await using ServiceProvider platform = platformServices.BuildServiceProvider();

            string appDirectory = platform.GetRequiredService<IAppDataLocation>().GetAppDirectory();
            options = await GhcpOptionsResolver.ResolveAsync(
                new GhcpOptionInputs
                {
                    Host = requested.Host,
                    Port = requested.Port,
                    AccountType = requested.AccountType,
                    Verbose = requested.Verbose,
                    ProxyEnv = requested.ProxyEnv,
                    GitHubApiBaseUrl = requested.GitHubApiBaseUrl,
                    GitHubBaseUrl = requested.GitHubBaseUrl,
                    UpstreamTimeoutSeconds = requested.UpstreamTimeoutSeconds,
                    IdleTimeoutSeconds = requested.IdleTimeoutSeconds,
                    UpstreamQueueConcurrency = requested.UpstreamQueueConcurrency,
                    UpstreamQueueMaxRetries = requested.UpstreamQueueMaxRetries,
                    UpstreamRecoveryBudgetSeconds = requested.UpstreamRecoveryBudgetSeconds,
                    UpstreamQueueBaseDelaySeconds = requested.UpstreamQueueBaseDelaySeconds,
                    UpstreamQueueMaxDelaySeconds = requested.UpstreamQueueMaxDelaySeconds,
                    RateLimitSeconds = requested.RateLimitSeconds,
                    Wait = requested.Wait,
                    Manual = requested.Manual,
                },
                environment,
                platform.GetRequiredService<IOwnerOnlyFileStore>(),
                Path.Combine(appDirectory, "config.json"),
                Warning(consoleError),
                cancellationToken,
                configurationLogger);

            RefuseUnsupportedSettings(options);
            if (options.File.AccountRouting is not null)
            {
                if (!string.IsNullOrWhiteSpace(requested.GitHubToken))
                {
                    throw new GhcpConfigurationException(
                        "--github-token cannot be used with accountRouting because it is not bound to a named account.");
                }

                if (!string.IsNullOrWhiteSpace(environment.GetVariable(GhcpEnvironment.GitHubToken)))
                {
                    throw new GhcpConfigurationException(
                        "GHCP_GITHUB_TOKEN cannot be used with accountRouting because it is not bound to a named account.");
                }
            }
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
        WriteExposureWarningIfNeeded(options.Host.Value, consoleError);

        ServiceCollection bootstrapServices = CreateBootstrapServices(
            environment,
            timeProvider,
            proxy,
            requested.ConfigureSocketsHandler,
            trustAnchors,
            options.Verbose.Value,
            bootstrapPrimaryHandlerFactory);

        string editorVersion;
        GitHubTokenOrigin? origin = null;
        RoutedAccountStartupInput? routedInput = null;
        try
        {
            await using ServiceProvider provider = bootstrapServices.BuildServiceProvider();
            if (options.File.AccountRouting is { } routing)
            {
                string credentialsPath = GitHubTokenStore.GitHubTokenStore.CredentialsPath(
                    provider.GetRequiredService<IAppDataLocation>().GetAppDirectory());
                GitHubCredentialSnapshot? snapshot = await provider
                    .GetRequiredService<GitHubTokenStore.GitHubTokenStore>()
                    .ReadAsync(
                        credentialsPath,
                        warning => consoleError.WriteLine("ghcp: warning: " + warning),
                        cancellationToken);
                var credentials = new Dictionary<string, RoutedAccountCredential>(StringComparer.Ordinal);
                if (snapshot is not null)
                {
                    foreach ((string name, GitHubStoredCredential stored) in snapshot.Accounts)
                    {
                        credentials[name] = new RoutedAccountCredential(name, stored.GitHubToken, stored.GheDomain);
                    }
                }

                routedInput = RoutedAccountStartup.Prepare(
                    routing,
                    credentials,
                    options.GitHubApiBaseUrl.Value,
                    options.AccountType.Value);
                editorVersion = await ResolveEditorVersionAsync(options, provider, timeProvider, cancellationToken);
            }
            else
            {
                editorVersion = await ResolveEditorVersionAsync(options, provider, timeProvider, cancellationToken);
                origin = await ResolveOriginAsync(
                    requested,
                    environment,
                    options.GitHubBaseUrl.Value,
                    options.GitHubApiBaseUrl.Value,
                    provider.GetRequiredService<IAppDataLocation>(),
                    provider.GetRequiredService<GitHubTokenStore.GitHubTokenStore>(),
                    provider.GetRequiredService<GitHubDeviceFlowClient>(),
                    consoleOut,
                    consoleError,
                    cancellationToken);
            }
        }
        catch (Exception ex) when (ex is AppDataLocationException or StartOriginUsageException)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 2;
        }
        catch (Exception ex)
            when (ex is CopilotTokenExchangeException or GitHubDeviceFlowException or GitHubTokenStoreException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException or SocketException)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 1;
        }

        if (options.Verbose.Value)
        {
            GhcpOptionsDump.Write(
                options,
                gitHubTokenPresent: origin is { Token.Length: > 0 },
                origin?.Source ?? GhcpOptionSource.Default,
                consoleError);
        }

        // Test seam: an ephemeral bind overrides the resolved port here, after the resolver has validated
        // --port (0 stays exit 2 at the CLI).
        int listenPort = requested.BindEphemeralPort is null ? options.Port.Value : 0;

        var resolved = new GhcpRuntimeOptions
        {
            Host = options.Host.Value,
            Port = listenPort,
            GitHubToken = origin?.Token ?? string.Empty,
            GitHubApiBaseUrl = options.GitHubApiBaseUrl.Value,
            AccountType = options.AccountType.Value,
            EditorVersion = editorVersion,
            ModelFallback = options.ModelFallback,
            OverloadFallbacks = options.OverloadFallbacks,
            UpstreamTimeoutSeconds = options.UpstreamTimeoutSeconds.Value,
            IdleTimeoutSeconds = options.IdleTimeoutSeconds.Value,
            UpstreamQueueConcurrency = options.UpstreamQueueConcurrency.Value,
            UpstreamQueueMaxRetries = options.UpstreamQueueMaxRetries.Value,
            UpstreamRecoveryBudgetSeconds = options.UpstreamRecoveryBudgetSeconds.Value,
            UpstreamQueueBaseDelaySeconds = options.UpstreamQueueBaseDelaySeconds.Value,
            UpstreamQueueMaxDelaySeconds = options.UpstreamQueueMaxDelaySeconds.Value,
            RateLimitSeconds = options.RateLimitSeconds.Value,
            Wait = options.Wait.Value,
            Manual = options.Manual.Value,
            UseFunctionApplyPatch = options.File.EffectiveUseFunctionApplyPatch,
            ResponsesChatCompletionsFallback = options.File.EffectiveResponsesChatCompletionsFallback,
            CrossWireReach = options.File.EffectiveCrossWireReach,
            ShowToken = requested.ShowToken,
            Verbose = options.Verbose.Value,
            UpstreamProxy = proxy,
            TrustAnchors = trustAnchors,
            ShutdownTimeout = requested.ShutdownTimeout,
            TimeProvider = timeProvider,
            ConsoleOut = consoleOut,
            ConsoleError = consoleError,
            // Only a host-injected writer replaces the platform's fail-closed standard error: the
            // CLI's own Console.Error would swallow a broken pipe and leave an unanswerable prompt.
            ApprovalConsoleError = approvalError,
            ConfigureSocketsHandler = requested.ConfigureSocketsHandler,
        };

        try
        {
            await using WebApplication app = await GhcpApplication.CreateAsync(
                resolved,
                routedInput,
                configureBuilder: null,
                cancellationToken);
            await app.StartAsync(cancellationToken);
            string localProxy = GhcpApplication.BuildUrl(options.Host.Value, listenPort);
            if (routedInput is not null)
            {
                localProxy = GhcpApplication.BuildUrl(routedInput.Routing.BaseHostname, listenPort);
            }

            if (requested.BindEphemeralPort is { } reportBoundPort)
            {
                string? bound = BoundListenUrl(app);
                localProxy = bound is not null
                    && routedInput is not null
                    && Uri.TryCreate(bound, UriKind.Absolute, out Uri? boundUri)
                    ? GhcpApplication.BuildUrl(routedInput.Routing.BaseHostname, boundUri.Port)
                    : bound ?? localProxy;
                reportBoundPort(localProxy);
            }

            WriteBanner(app, options, origin, environment, consoleOut, localProxy);
            await app.WaitForShutdownAsync(cancellationToken);
            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex)
            when (ex is UpstreamFailureException or ModelCatalogException or CopilotTokenExchangeException or InvalidOperationException or IOException or HttpRequestException or SocketException or UnauthorizedAccessException or FormatException)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 1;
        }
    }

    internal static ServiceCollection CreateBootstrapServices(
        IPlatformEnvironment environment,
        TimeProvider timeProvider,
        IWebProxy? proxy,
        Action<SocketsHttpHandler>? configureSocketsHandler,
        UpstreamTrustAnchors? trustAnchors,
        bool verbose,
        Func<HttpMessageHandler>? bootstrapPrimaryHandlerFactory = null)
    {
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services, environment, timeProvider);
        CopilotHttpClientSetup.AddUpstreamClients(
            services,
            bootstrapPrimaryHandlerFactory,
            proxy,
            configureSocketsHandler,
            trustAnchors);
        services.AddLogging(logging => logging.SetMinimumLevel(verbose ? LogLevel.Debug : LogLevel.Warning));
        services.AddSingleton<GitHubTokenStore.GitHubTokenStore>();
        services.AddSingleton<GitHubDeviceFlowClient>();
        return services;
    }

    /// <summary>Resolves the editor version once, before the first GitHub API call of the process.</summary>
    public static Task<string> ResolveEditorVersionAsync(
        GhcpOptions options,
        IServiceProvider provider,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var resolver = new EditorVersionResolver(
            options.EditorVersionUrl.Value,
            options.EditorVersionLocalProbe.Value,
            provider.GetRequiredService<IHttpClientFactory>(),
            provider.GetRequiredService<IEditorInstallProbe>(),
            provider.GetRequiredService<IExternalProcessLauncher>(),
            timeProvider);

        return resolver.ResolveAsync(cancellationToken);
    }

    public static void RefuseUnsupportedSettings(GhcpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.File.GheDomain is { } gheDomain && gheDomain.Trim().Length > 0)
        {
            throw new GhcpConfigurationException("config.json gheDomain needs Goal 0013");
        }
    }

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
        CancellationToken cancellationToken)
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
            if (!string.IsNullOrEmpty(stored.GheDomain))
            {
                throw new InvalidOperationException("GHE accounts need Goal 0013.");
            }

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
            accountName: stored?.AccountName,
            authorizedToken,
            gheDomain: null,
            warning => consoleError.WriteLine("ghcp: warning: " + warning),
            cancellationToken);

        return new GitHubTokenOrigin(authorizedToken, authorizedIdentity.Login, GhcpOptionSource.DeviceFlow);
    }

    // security.md "Network exposure": a non-loopback bind needs a warning that the Copilot quota is shared.
    public static void WriteExposureWarningIfNeeded(string host, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);

        if (!LoopbackHost.IsLoopback(host))
        {
            writer.WriteLine(
                $"ghcp: warning: binding {host} exposes the proxy to the network; every client that can reach it can spend the Copilot quota of the signed-in account.");
        }
    }

    private static void WriteBanner(
        WebApplication app,
        GhcpOptions options,
        GitHubTokenOrigin? origin,
        IPlatformEnvironment environment,
        TextWriter consoleOut,
        string localProxy)
    {
        AccountRuntimeTable table = app.Services.GetRequiredService<AccountRuntimeTable>();
        AccountRuntime runtime = table.DefaultRuntime;
        ModelFallbackValues fallbacks = options.ModelFallback.Resolve(runtime.Catalog.ModelIdSet);
        Uri? bearerBase = (runtime.Bearer as CopilotBearerSource)?.ApiBase;
        string endpoint = (bearerBase?.AbsoluteUri ?? runtime.GitHubApiBaseUrl.AbsoluteUri).TrimEnd('/');
        string account = table.RoutingEnabled && table.Routing is { } routing
            ? routing.DefaultAccount
            : origin?.Login ?? "default";

        var input = new StartupBannerInput(
            GhcpVersion.Informational,
            account,
            endpoint,
            localProxy,
            fallbacks);

        StartupBanner.Write(
            consoleOut,
            input,
            ConsoleColorSupport.IsColorSupported(environment, Environment.GetCommandLineArgs()));
    }

    private static Action<string> Warning(TextWriter consoleError) =>
        warning => consoleError.WriteLine("ghcp: warning: " + warning);

    private static string? BoundListenUrl(WebApplication app) =>
        app.Services.GetRequiredService<IServer>()
            .Features
            .Get<IServerAddressesFeature>()?
            .Addresses
            .FirstOrDefault();
}
