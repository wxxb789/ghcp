using System.CommandLine;
using System.Net;
using System.Net.Sockets;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.ClaudeCodeLaunchLine;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubDeviceFlow;
using Ghcp.Features.GitHubEnterpriseDomain;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Features.M365Target;
using Ghcp.Features.M365TargetGate;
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
using LaunchLine = Ghcp.Features.ClaudeCodeLaunchLine.ClaudeCodeLaunchLine;
using Registry = Ghcp.Features.AccountRegistry.AccountRegistry;
using Target = Ghcp.Features.M365Target.M365Target;

namespace Ghcp.Features.StartCommand;

public static partial class StartCommand
{
    public static Command Create(
        TextWriter consoleOut,
        TextWriter consoleError,
        IPlatformEnvironment environment,
        Action<SocketsHttpHandler>? configureSocketsHandler,
        ILogger? configurationLogger = null,
        TimeProvider? timeProvider = null,
        TextWriter? approvalError = null,
        TextReader? consoleIn = null,
        ICommandShellDetector? commandShellDetectorOverride = null)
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

        var dumpFailedPayloads = new Option<bool>("--dump-failed-payloads", "-D")
        {
            Description = "Dump failed /responses payloads on upstream 400 errors.",
        };

        var claudeCode = new Option<bool>("--claude-code", "-c")
        {
            Description = "Generate a command to launch Claude Code with Copilot API config",
        };

        var gheDomain = new Option<string?>("--ghe-domain", "--ghe")
        {
            Description = "Company GHE domain for GitHub Enterprise Cloud (e.g. company.ghe.com).",
        };

        var upstream = new Option<string?>("--upstream")
        {
            Description = "Upstream route target: github (default) or m365.",
        };

        var mscAuthAccount = new Option<string?>("--msc-auth-account")
        {
            Description = "Explicit M365 broker account selector (username or home account ID).",
        };

        var runtimeStats = new Option<bool>("--runtime-stats")
        {
            Description = "Expose the loopback-only GET /_ghcp/runtime-stats benchmark snapshot endpoint.",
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
        command.Options.Add(dumpFailedPayloads);
        command.Options.Add(claudeCode);
        command.Options.Add(gheDomain);
        command.Options.Add(upstream);
        command.Options.Add(mscAuthAccount);
        command.Options.Add(runtimeStats);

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
                DumpFailedPayloads = parseResult.GetValue(dumpFailedPayloads),
                ClaudeCode = parseResult.GetValue(claudeCode),
                GheDomain = parseResult.GetValue(gheDomain),
                Upstream = parseResult.GetValue(upstream),
                MscAuthAccount = parseResult.GetValue(mscAuthAccount),
                RuntimeStats = parseResult.GetValue(runtimeStats),
            },
            environment,
            timeProvider ?? TimeProvider.System,
            consoleOut,
            consoleError,
            cancellationToken,
            configurationLogger: configurationLogger,
            approvalError: approvalError,
            consoleIn: consoleIn,
            commandShellDetectorOverride: commandShellDetectorOverride));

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
        TextWriter? approvalError = null,
        IOwnerOnlyFileStore? ownerOnlyFileStoreOverride = null,
        IProcessLiveness? processLivenessOverride = null,
        TextReader? consoleIn = null,
        ICommandShellDetector? commandShellDetectorOverride = null)
    {
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(environment);
        bool m365OnlyRequested = string.Equals(requested.Upstream, "m365", StringComparison.Ordinal);

        GhcpOptions options;
        string appDirectory;
        IOwnerOnlyFileStore platformFileStore;
        IProcessLiveness processLiveness;
        AccountManagementPaths paths;
        try
        {
            var platformServices = new ServiceCollection();
            PlatformRegistration.AddGhcpPlatform(platformServices, environment, timeProvider);
            if (ownerOnlyFileStoreOverride is not null)
            {
                platformServices.AddSingleton(ownerOnlyFileStoreOverride);
            }

            if (processLivenessOverride is not null)
            {
                platformServices.AddSingleton(processLivenessOverride);
            }

            await using ServiceProvider platform = platformServices.BuildServiceProvider();

            appDirectory = platform.GetRequiredService<IAppDataLocation>().GetAppDirectory();
            platformFileStore = platform.GetRequiredService<IOwnerOnlyFileStore>();
            processLiveness = platform.GetRequiredService<IProcessLiveness>();
            paths = AccountManagementPaths.FromAppDirectory(appDirectory);
            await new AccountManagementTransaction(platformFileStore, processLiveness)
                .RecoverAsync(paths, cancellationToken);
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
                    DumpFailedPayloads = requested.DumpFailedPayloads,
                },
                environment,
                platformFileStore,
                Path.Combine(appDirectory, "config.json"),
                Warning(consoleError),
                cancellationToken,
                configurationLogger);

            if (!m365OnlyRequested && options.File.AccountRouting is not null)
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

                if (requested.GheDomain is not null)
                {
                    throw new GhcpConfigurationException(
                        "--ghe-domain cannot be used with accountRouting; configure the tenant on each named credential.");
                }
            }
            else if (!m365OnlyRequested && requested.GheDomain is { Length: > 0 } gheValue)
            {
                try
                {
                    GheDomainNormalizer.Normalize(gheValue);
                }
                catch (GheDomainException ex)
                {
                    throw new GhcpUsageException(ex.Message);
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
        catch (AccountManagementException ex)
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
        bool m365Only = m365OnlyRequested
            || M365TargetGateBind.IsM365OnlyRouting(
                options.File.AccountRouting?.DefaultAccount,
                options.File.AccountRouting?.Hostnames.Values);
        string bindHost = M365TargetGateBind.ResolveHost(options.Host.Value, m365Only);
        if (M365TargetGateBind.Warning(requested.Host, m365Only) is { } bindWarning)
        {
            consoleError.WriteLine("ghcp: warning: " + bindWarning);
        }

        WriteExposureWarningIfNeeded(bindHost, consoleError);

        ServiceCollection bootstrapServices = CreateBootstrapServices(
            environment,
            timeProvider,
            proxy,
            requested.ConfigureSocketsHandler,
            trustAnchors,
            options.Verbose.Value,
            bootstrapPrimaryHandlerFactory);

        GitHubTokenOrigin? origin = null;
        RoutedAccountStartupInput? routedInput = null;
        LegacyStartResolved? legacyResolved = null;
        await using ServiceProvider provider = bootstrapServices.BuildServiceProvider();
        // Start the editor probe now: it overlaps credential/config work, host construction and
        // account startup (token exchange and catalog). The probe's result is published as soon as it
        // resolves, and no startup step waits for it, so this needs no cancellation of its own.
        Task<string> editorVersionProbe = ResolveEditorVersionAsync(options, provider, timeProvider, cancellationToken);
        try
        {
            RoutedM365Settings m365Settings = BuildM365Settings(options.File.M365, requested.MscAuthAccount);
            if (m365OnlyRequested)
            {
                routedInput = RoutedAccountStartup.Prepare(
                    M365OnlyRoutingTable(),
                    new Dictionary<string, RoutedAccountCredential>(StringComparer.Ordinal),
                    options.GitHubApiBaseUrl.Value,
                    options.AccountType.Value,
                    gitHubApiBaseUrlOverridden: false,
                    m365: m365Settings);
            }
            else if (options.File.AccountRouting is { } routing)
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
                    options.AccountType.Value,
                    gitHubApiBaseUrlOverridden: options.GitHubApiBaseUrl.Source != GhcpOptionSource.Default,
                    m365: m365Settings);
            }
            else
            {
                IAppDataLocation appDataLocation = provider.GetRequiredService<IAppDataLocation>();
                var configStore = new ConfigFileStore(
                    paths.ConfigPath,
                    platformFileStore,
                    Warning(consoleError),
                    provider.GetRequiredService<ILoggerFactory>().CreateLogger<ConfigFileStore>(),
                    options.File);
                legacyResolved = await ResolveLegacyStartAsync(
                    requested,
                    environment,
                    options,
                    appDataLocation,
                    provider.GetRequiredService<GitHubTokenStore.GitHubTokenStore>(),
                    provider.GetRequiredService<GitHubDeviceFlowClient>(),
                    configStore,
                    paths,
                    consoleOut,
                    consoleError,
                    cancellationToken);
                origin = legacyResolved.Origin;
            }
        }
        catch (Exception ex) when (ex is AppDataLocationException or StartOriginUsageException)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 2;
        }
        catch (Exception ex)
            when (ex is CopilotTokenExchangeException or GitHubDeviceFlowException or GitHubTokenStoreException or GheDomainException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException or SocketException)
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

        // Test seam: an ephemeral bind overrides the resolved port here, after the resolver has validated --port (0 stays exit 2 at the CLI).
        int listenPort = requested.BindEphemeralPort is null ? options.Port.Value : 0;
        Uri gitHubApiBaseUrl = legacyResolved?.GitHubApiBaseUrl ?? options.GitHubApiBaseUrl.Value;
        string accountType = legacyResolved?.AccountType ?? options.AccountType.Value;
        string? gheDomain = legacyResolved?.GheDomain;
        var resolved = new GhcpRuntimeOptions(options.File)
        {
            Host = bindHost,
            Port = listenPort,
            GitHubToken = origin?.Token ?? string.Empty,
            GitHubApiBaseUrl = gitHubApiBaseUrl,
            GitHubBaseUrlOverride = options.GitHubBaseUrl.Source == GhcpOptionSource.Default ? null : options.GitHubBaseUrl.Value,
            GitHubApiBaseUrlOverride = options.GitHubApiBaseUrl.Source == GhcpOptionSource.Default ? null : options.GitHubApiBaseUrl.Value,
            AccountType = accountType,
            GheDomain = gheDomain,
            LegacyAccountName = legacyResolved?.RuntimeAccountName,
            ModelFallback = options.ModelFallback,
            M365Config = options.File.M365,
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
            DumpFailedPayloads = options.DumpFailedPayloads.Value,
            RuntimeStats = requested.RuntimeStats,
            UseFunctionApplyPatch = options.File.EffectiveUseFunctionApplyPatch,
            ResponsesChatCompletionsFallback = options.File.EffectiveResponsesChatCompletionsFallback,
            ResponsesOfficialEmulator = options.File.EffectiveResponsesOfficialEmulator,
            ResponsesOfficialEmulatorTtlSeconds = options.File.EffectiveResponsesOfficialEmulatorTtlSeconds,
            CrossWireReach = options.File.EffectiveCrossWireReach,
            ModelRewrites = options.File.EffectiveModelRewrites,
            SmallModel = options.File.EffectiveSmallModel,
            CompactUseSmallModel = options.File.EffectiveCompactUseSmallModel,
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
            PrimaryHandlerFactory = requested.PrimaryHandlerFactory,
        };

        Registry? migratedRegistry = null;
        try
        {
            await using WebApplication app = await GhcpApplication.CreateAsync(
                resolved,
                routedInput,
                configureBuilder: requested.ConfigureServices is null
                    ? null
                    : builder => requested.ConfigureServices(builder.Services),
                cancellationToken,
                legacyGitHubLogin: origin?.Login,
                editorVersionTask: editorVersionProbe);
            if (legacyResolved?.Migration is { } initialMigration && legacyResolved.ConfigStore is { } legacyConfigStore)
            {
                GitHubTokenStore.GitHubTokenStore tokenStore = provider.GetRequiredService<GitHubTokenStore.GitHubTokenStore>();
                GitHubCredentialSnapshot? credentialsAfterSetup = await tokenStore.ReadAsync(
                    paths.CredentialsPath,
                    Warning(consoleError),
                    cancellationToken);
                LegacyAccountMigration validated = LegacyAccountMigration.ValidateAfterSetup(
                    initialMigration,
                    credentialsAfterSetup);
                AccountRuntimeTable table = app.Services.GetRequiredService<AccountRuntimeTable>();
                migratedRegistry = await LegacyAccountMigration.BootstrapAsync(
                    validated,
                    table.DefaultRuntime,
                    table,
                    paths,
                    platformFileStore,
                    processLiveness,
                    legacyConfigStore,
                    tokenStore,
                    Warning(consoleError),
                    cancellationToken);
            }

            AccountRegistryAccessor registryAccessor = app.Services.GetRequiredService<AccountRegistryAccessor>();
            if (migratedRegistry is not null)
            {
                registryAccessor.Attach(migratedRegistry);
            }
            else if (routedInput is not null)
            {
                AccountRegistryFactory.AttachRouted(
                    registryAccessor,
                    app.Services,
                    routedInput,
                    paths,
                    platformFileStore,
                    processLiveness,
                    provider.GetRequiredService<GitHubTokenStore.GitHubTokenStore>(),
                    provider.GetRequiredService<ILoggerFactory>(),
                    options.File,
                    Warning(consoleError));
            }

            await app.StartAsync(cancellationToken);
            string localProxy = GhcpApplication.BuildUrl(bindHost, listenPort);
            string? routingBaseHostname = routedInput?.Routing.BaseHostname
                ?? (migratedRegistry is { } migrated
                    ? migrated.GetRoutingSummary() is { RoutingEnabled: true } summary ? summary.BaseHostname : null
                    : null);
            if (routingBaseHostname is not null)
            {
                localProxy = GhcpApplication.BuildUrl(routingBaseHostname, listenPort);
            }

            if (requested.BindEphemeralPort is { } reportBoundPort)
            {
                string? bound = BoundListenUrl(app);
                localProxy = bound is not null
                    && routingBaseHostname is not null
                    && Uri.TryCreate(bound, UriKind.Absolute, out Uri? boundUri)
                    ? GhcpApplication.BuildUrl(routingBaseHostname, boundUri.Port)
                    : bound ?? localProxy;
                reportBoundPort(localProxy);
            }

            if (requested.ClaudeCode)
            {
                cancellationToken.ThrowIfCancellationRequested();
                WriteClaudeCodeLaunchLine(app.Services, localProxy, m365Only, consoleIn ?? Console.In,
                    consoleOut, consoleError, commandShellDetectorOverride);
            }

            WriteBanner(app, options, origin, environment, consoleOut, localProxy);
            await app.WaitForShutdownAsync(cancellationToken);
            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
        catch (ClaudeCodeCancelledException)
        {
            consoleError.WriteLine("ghcp: Claude Code model selection was cancelled.");
            return 2;
        }
        catch (Exception ex)
            when (ex is UpstreamFailureException or ModelCatalogException or CopilotTokenExchangeException or AccountManagementException or InvalidOperationException or IOException or HttpRequestException or SocketException or UnauthorizedAccessException or FormatException)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 1;
        }
    }

    private static void WriteClaudeCodeLaunchLine(
        IServiceProvider services, string localProxy, bool m365Only, TextReader consoleIn,
        TextWriter consoleOut, TextWriter consoleError, ICommandShellDetector? commandShellDetectorOverride)
    {
        AccountRuntimeTable table = services.GetRequiredService<AccountRuntimeTable>();
        IReadOnlyList<string> ids = ClaudeCodeModelChoice.SelectableModelIds(table.DefaultRuntime.Catalog.Models);
        if (ids.Count == 0)
        {
            if (!m365Only && !table.RoutingEnabled)
            {
                throw new InvalidOperationException("Models should be loaded by now");
            }

            consoleError.WriteLine("ghcp: warning: Skipping the Claude Code command: the default target has no models yet.");
            return;
        }

        ICommandShellDetector detector = commandShellDetectorOverride ?? services.GetRequiredService<ICommandShellDetector>();
        (string selected, string small) = new ClaudeCodePrompt(consoleIn, consoleOut).SelectModels(ids);
        string line = LaunchLine.Build(detector.Detect(), localProxy, selected, small);
        consoleOut.WriteLine("Claude Code command:");
        consoleOut.WriteLine(line);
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
        string endpoint = (bearerBase?.AbsoluteUri
            ?? (runtime.Bearer as Target)?.Endpoint.AbsoluteUri
            ?? runtime.GitHubApiBaseUrl?.AbsoluteUri
            ?? options.GitHubApiBaseUrl.Value.AbsoluteUri).TrimEnd('/');
        string account = origin?.Login
            ?? (table.RoutingEnabled && table.Routing is { } routing ? routing.DefaultAccount : "default");

        string dashboardUrl = new UriBuilder(new Uri(new Uri(localProxy), "/dashboard"))
        {
            Host = "127.0.0.1",
        }.Uri.AbsoluteUri;

        var input = new StartupBannerInput(
            GhcpVersion.Informational,
            account,
            endpoint,
            dashboardUrl,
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
