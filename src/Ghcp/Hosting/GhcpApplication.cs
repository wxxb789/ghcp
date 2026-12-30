using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.ChatCompletions;
using Ghcp.Features.CopilotDecisionsWire;
using Ghcp.Features.CopilotSystemOneWire;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.DashboardAccounts;
using Ghcp.Features.DashboardBehavior;
using Ghcp.Features.DashboardM365;
using Ghcp.Features.DashboardModels;
using Ghcp.Features.DashboardOverview;
using Ghcp.Features.DashboardRefresh;
using Ghcp.Features.DashboardRequests;
using Ghcp.Features.DashboardShell;
using Ghcp.Features.Decisions;
using Ghcp.Features.Embeddings;
using Ghcp.Features.FailedPayloadDump;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.Health;
using Ghcp.Features.ImagesGenerations;
using Ghcp.Features.LoopbackCors;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.M365TargetGate;
using Ghcp.Features.Messages;
using Ghcp.Features.MessagesCountTokens;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.ModelRoutingPolicy;
using Ghcp.Features.ModelsList;
using Ghcp.Features.RequestActivity;
using Ghcp.Features.RequestConsoleLog;
using Ghcp.Features.RequestCorrelation;
using Ghcp.Features.RequestGuard;
using Ghcp.Features.Responses;
using Ghcp.Features.ResponsesResources;
using Ghcp.Features.RuntimeStats;
using Ghcp.Features.SystemOne;
using Ghcp.Features.TokenStatus;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Features.UsageStatus;
using Ghcp.Kernel.InboundGuard;
using Ghcp.Kernel.RequestBody;
using Ghcp.Kernel.RequestTargetPath;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.Kernel.Wire;
using Ghcp.Platform;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Hosting;
using Dump = Ghcp.Features.FailedPayloadDump.FailedPayloadDump;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Hosting;

public static class GhcpApplication
{
    public static readonly TimeSpan DefaultShutdownTimeout = TimeSpan.FromSeconds(30);

    public static Task<WebApplication> CreateAsync(
        GhcpRuntimeOptions options,
        Action<WebApplicationBuilder>? configureBuilder,
        CancellationToken cancellationToken) =>
        CreateAsync(options, routed: null, configureBuilder, cancellationToken);

    public static async Task<WebApplication> CreateAsync(
        GhcpRuntimeOptions options,
        RoutedAccountStartupInput? routed,
        Action<WebApplicationBuilder>? configureBuilder,
        CancellationToken cancellationToken,
        string? legacyGitHubLogin = null,
        Task<string>? editorVersionTask = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        // Publish the probe's result the moment it resolves instead of only when it is awaited below:
        // account startup (token exchange, catalog) then overlaps the probe, and every upstream call
        // made before the probe finished carries the fallback version. The await before the host binds
        // still enforces the probe's deadline and surfaces its failure.
        if (editorVersionTask is not null)
        {
            editorVersionTask = PublishEditorVersionAsync(options, editorVersionTask);
        }

        TimeProvider timeProvider = options.TimeProvider ?? TimeProvider.System;
        DateTimeOffset startupStartedAt = timeProvider.GetUtcNow();
        TextWriter consoleOut = options.ConsoleOut ?? Console.Out;
        TextWriter consoleError = options.ConsoleError ?? Console.Error;
        CopilotAccountType accountType = CopilotAccountTypeDefaults.ParseOrDefault(
            options.AccountType,
            warning => consoleError.WriteLine("ghcp: warning: " + warning));
        TimeSpan shutdownTimeout = options.ShutdownTimeout ?? DefaultShutdownTimeout;

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        bool m365Only = M365TargetGateBind.IsM365OnlyRouting(routed?.Routing);
        string bindHost = M365TargetGateBind.ResolveHost(options.Host, m365Only);
        builder.WebHost.UseUrls(BuildUrl(bindHost, options.Port));
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Limits.MaxRequestBodySize = RequestLimits.JsonBytes;
            if (options.IdleTimeoutSeconds is int idleTimeout)
            {
                server.Limits.KeepAliveTimeout = idleTimeout == 0
                    ? Timeout.InfiniteTimeSpan
                    : TimeSpan.FromSeconds(idleTimeout);
            }
        });

        builder.Logging.SetMinimumLevel(options.Verbose ? LogLevel.Debug : LogLevel.Warning);
        builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = shutdownTimeout);

        builder.Services.AddSingleton(timeProvider);
        PlatformRegistration.AddGhcpPlatform(builder.Services, timeProvider: timeProvider);
        builder.Services.AddSingleton(options);
        if (options.Manual)
        {
            // The prompt has its own writer: a host-injected diagnostic console error must not
            // replace the fail-closed standard error the approval console defaults to.
            PlatformRegistration.AddGhcpApprovalConsole(builder.Services, options.ApprovalConsoleError);
        }

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton<AccountRuntimeTable>();
        builder.Services.AddSingleton<AccountRuntimeAccessor>();
        builder.Services.AddSingleton<AccountRegistryAccessor>();
        builder.Services.AddSingleton<RequestActivityStore>();
        builder.Services.AddSingleton<RequestActivityAccessor>();
        builder.Services.AddSingleton<RequestCorrelationAccessor>();
        builder.Services.AddSingleton<RequestCorrelationMiddleware>();
        builder.Services.AddSingleton(new RequestConsoleLogWriter(options.ConsoleOut, options.ConsoleError, options.Verbose));
        builder.Services.AddSingleton(sp => new RecoveryEventLog(options.ConsoleError));
        CopilotHttpClientSetup.AddUpstreamClients(
            builder.Services,
            options.PrimaryHandlerFactory,
            options.UpstreamProxy,
            options.ConfigureSocketsHandler,
            options.TrustAnchors);
        builder.Services.AddSingleton(new ResponsesShapingOptions(
            options.UseFunctionApplyPatch,
            options.ResponsesChatCompletionsFallback,
            options.CrossWireReach,
            options.ResponsesOfficialEmulator));
        var requestPolicies = new RequestPolicyOptions
        {
            AcceptToolReference = options.AcceptToolReference,
            ModelReasoningEfforts = options.ModelReasoningEfforts,
            ResponsesApiAutoCompactInput = options.ResponsesApiAutoCompactInput,
            ResponsesApiAutoContextManagement = options.ResponsesApiAutoContextManagement,
            ResponsesApiContextManagementModels = options.ResponsesApiContextManagementModels,
            ResponsesApiParameterFilters =
            [
                .. options.ResponsesApiParameterFilters.Select(
                    static rule => new ResponseParameterFilterRule(rule.Models, rule.Params)),
            ],
            ResponsesApiParameterFiltersReplaceDefault = options.ResponsesApiParameterFiltersReplaceDefault,
        };
        builder.Services.AddSingleton(requestPolicies);
        builder.Services.AddSingleton(options.OverloadFallbacks);
        builder.Services.AddSingleton(sp =>
            sp.GetRequiredService<GhcpRuntimeOptions>().ModelFallback ?? ModelFallbackSelection.CreateDefault());
        builder.Services.AddSingleton(sp => new CopilotUsageClient(sp.GetRequiredService<AccountRuntimeAccessor>()));
        builder.Services.AddSingleton(sp =>
        {
            AccountRuntimeAccessor runtimeAccessor = sp.GetRequiredService<AccountRuntimeAccessor>();
            CopilotUsageClient usageClient = sp.GetRequiredService<CopilotUsageClient>();
            return new DashboardQuotaCache(
                (runtime, cancellationToken) =>
                {
                    using IDisposable scope = runtimeAccessor.Bind(runtime);
                    return usageClient.GetQuotaAsync(cancellationToken);
                },
                timeProvider);
        });
        builder.Services.AddSingleton(sp =>
        {
            AccountRuntimeAccessor runtimeAccessor = sp.GetRequiredService<AccountRuntimeAccessor>();
            ModelFallbackSelection fallback = sp.GetRequiredService<ModelFallbackSelection>();
            return new DashboardBehaviorInput
            {
                LiveModelRouting = () =>
                {
                    AccountRuntime runtime = runtimeAccessor.Current;
                    ModelFallbackValues values = fallback.Resolve(runtime.Catalog.ModelIdSet);
                    return new DashboardBehaviorLiveRouting(
                        runtime.Catalog.Models is { Count: > 0 },
                        new DashboardBehaviorFamilyFallbacks(
                            values.ClaudeOpus,
                            values.ClaudeSonnet,
                            values.ClaudeHaiku));
                },
                OverloadFallbacks = options.OverloadFallbacks.Entries,
                ResponsesChatCompletionsFallback = options.ResponsesChatCompletionsFallback,
                FunctionApplyPatch = options.UseFunctionApplyPatch,
            };
        });
        builder.Services.AddSingleton(sp => new DashboardOverviewHandler(
            sp.GetRequiredService<AccountRuntimeAccessor>(),
            sp.GetRequiredService<RequestActivityStore>(),
            sp.GetRequiredService<DashboardQuotaCache>(),
            sp.GetRequiredService<AccountRegistryAccessor>(),
            timeProvider,
            startupStartedAt));
        builder.Services.AddSingleton(sp => new DashboardRequestsHandler(
            sp.GetRequiredService<RequestActivityStore>(),
            timeProvider));
        builder.Services.AddSingleton(sp => new DashboardModelsHandler(
            sp.GetRequiredService<AccountRuntimeAccessor>(),
            sp.GetRequiredService<AccountRegistryAccessor>(),
            options.ResponsesChatCompletionsFallback,
            timeProvider));
        builder.Services.AddSingleton(sp => new DashboardBehaviorHandler(
            sp.GetRequiredService<RequestActivityStore>(),
            sp.GetRequiredService<DashboardBehaviorInput>(),
            timeProvider));
        builder.Services.AddSingleton(sp => new ModelResolver(
            sp.GetRequiredService<AccountRuntimeAccessor>(),
            sp.GetRequiredService<ModelFallbackSelection>()));
        builder.Services.AddSingleton(sp =>
        {
            GhcpRuntimeOptions runtime = sp.GetRequiredService<GhcpRuntimeOptions>();
            return new ModelRoutingOptions(
                runtime.ModelRewrites,
                runtime.SmallModel,
                runtime.CompactUseSmallModel);
        });
        builder.Services.AddSingleton(sp => new GenerativePipelineRunner(
            sp.GetRequiredService<AccountRuntimeAccessor>(),
            sp.GetRequiredService<ModelResolver>(),
            sp.GetService<ILogger<GenerativePipelineRunner>>(),
            sp.GetRequiredService<ResponsesShapingOptions>(),
            sp.GetRequiredService<OverloadFallbackMap>(),
            sp.GetRequiredService<ModelRoutingOptions>(),
            sp.GetRequiredService<RequestPolicyOptions>(),
            sp.GetRequiredService<RequestActivityAccessor>(),
            sp.GetRequiredService<Dump>()));
        builder.Services.AddSingleton(sp => new Dump(
            sp.GetRequiredService<IAppDataLocation>(),
            sp.GetRequiredService<IOwnerOnlyFileStore>(),
            timeProvider,
            options.DumpFailedPayloads,
            sp.GetService<ILogger<Dump>>() ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<Dump>.Instance));
        builder.Services.AddSingleton<ChatCompletionsHandler>();
        builder.Services.AddSingleton<MessagesHandler>();
        builder.Services.AddSingleton(sp => new MessagesCountTokensHandler(
            sp.GetRequiredService<ModelResolver>(),
            sp.GetRequiredService<AccountRuntimeAccessor>(),
            sp.GetRequiredService<ModelRoutingOptions>(),
            sp.GetRequiredService<RequestPolicyOptions>(),
            sp.GetRequiredService<RequestActivityAccessor>()));
        builder.Services.AddSingleton<ResponsesHandler>();
        builder.Services.AddSingleton(sp => new ResponsesResourcesHandler(
            sp.GetRequiredService<AccountRuntimeAccessor>(),
            sp.GetRequiredService<ResponsesShapingOptions>(),
            sp.GetRequiredService<RequestActivityAccessor>()));
        builder.Services.AddSingleton(sp => new EmbeddingsHandler(
            sp.GetRequiredService<AccountRuntimeAccessor>(),
            sp.GetRequiredService<RequestActivityAccessor>()));
        builder.Services.AddSingleton(sp => new ImagesModelAdmission(
            sp.GetRequiredService<AccountRuntimeAccessor>(),
            sp.GetRequiredService<ModelResolver>(),
            sp.GetRequiredService<RequestActivityAccessor>()));
        builder.Services.AddSingleton<ImagesHandler>();
        builder.Services.AddSingleton(sp => new DecisionModelAdmission(
            sp.GetRequiredService<AccountRuntimeAccessor>(),
            sp.GetRequiredService<ModelResolver>(),
            sp.GetRequiredService<RequestActivityAccessor>()));
        builder.Services.AddSingleton<DecisionsInboundAdapter>();
        builder.Services.AddSingleton<SystemOneInboundAdapter>();
        builder.Services.AddSingleton<CopilotDecisionsAdapter>();
        builder.Services.AddSingleton<CopilotSystemOneAdapter>();
        builder.Services.AddSingleton<DecisionsHandler>();
        builder.Services.AddSingleton<SystemOneHandler>();
        builder.Services.AddSingleton(sp => new ModelsListHandler(
            sp.GetRequiredService<AccountRuntimeAccessor>(),
            sp.GetRequiredService<RequestActivityAccessor>()));
        builder.Services.AddSingleton(sp => new TokenStatusHandler(sp.GetRequiredService<AccountRuntimeAccessor>()));
        builder.Services.AddSingleton(sp => new UsageStatusHandler(
            sp.GetRequiredService<CopilotUsageClient>(),
            sp.GetRequiredService<RequestActivityAccessor>()));
        builder.Services.AddSingleton(sp => new HealthHandler(sp.GetRequiredService<AccountRuntimeAccessor>()));
        builder.Services.AddSingleton<RuntimeStatsHandler>();
        builder.Services.AddSingleton(sp => new CopilotBearerSource(
            options.GitHubApiBaseUrl,
            options.GitHubToken,
            accountType,
            EditorVersionSource.Lazy(() => options.EditorVersion),
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<TimeProvider>(),
            options.ShowToken,
            consoleOut,
            sp.GetRequiredService<ILogger<CopilotBearerSource>>()));
        builder.Services.AddSingleton<IUpstreamBearerSource>(sp => sp.GetRequiredService<CopilotBearerSource>());
        builder.Services.AddSingleton(sp => new UpstreamAdmissionQueue(
            timeProvider,
            options.UpstreamQueueConcurrency,
            observer: sp.GetService<IUpstreamAdmissionObserver>()));
        builder.Services.AddSingleton(sp => new UpstreamDispatcher(
            sp.GetRequiredService<IHttpClientFactory>(),
            EditorVersionSource.Lazy(() => options.EditorVersion),
            timeProvider,
            sp.GetRequiredService<UpstreamAdmissionQueue>(),
            new UpstreamRecoveryOptions(
                options.UpstreamQueueMaxRetries,
                TimeSpan.FromSeconds(options.UpstreamRecoveryBudgetSeconds),
                ConfiguredDuration(options.UpstreamQueueBaseDelaySeconds),
                ConfiguredDuration(options.UpstreamQueueMaxDelaySeconds),
                options.UpstreamJitter),
            ConfiguredDuration(options.UpstreamTimeoutSeconds),
            sp.GetRequiredService<ILogger<UpstreamDispatcher>>(),
            sp.GetRequiredService<RecoveryEventLog>().Write));
        builder.Services.AddSingleton<ModelCatalogCache>();
        builder.Services.AddSingleton(sp =>
        {
            IHttpClientFactory httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
            ILoggerFactory loggerFactory = sp.GetRequiredService<ILoggerFactory>();
            RecoveryEventLog recoveryLog = sp.GetRequiredService<RecoveryEventLog>();
            return new RoutedHostingFactories(
                queue => new UpstreamDispatcher(
                    httpClientFactory,
                    EditorVersionSource.Lazy(() => options.EditorVersion),
                    timeProvider,
                    queue,
                    new UpstreamRecoveryOptions(
                        options.UpstreamQueueMaxRetries,
                        TimeSpan.FromSeconds(options.UpstreamRecoveryBudgetSeconds),
                        ConfiguredDuration(options.UpstreamQueueBaseDelaySeconds),
                        ConfiguredDuration(options.UpstreamQueueMaxDelaySeconds),
                        options.UpstreamJitter),
                    ConfiguredDuration(options.UpstreamTimeoutSeconds),
                    loggerFactory.CreateLogger<UpstreamDispatcher>(),
                    recoveryLog.Write),
                () => new RequestRateLimiter(
                    options.RateLimitSeconds,
                    options.Wait,
                    timeProvider,
                    loggerFactory.CreateLogger<RequestRateLimiter>()));
        });
        builder.Services.AddSingleton(sp => new RoutedHostingContext(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<ILoggerFactory>(),
            timeProvider,
            EditorVersionSource.Lazy(() => options.EditorVersion),
            ShowToken: routed is null && options.ShowToken,
            consoleOut,
            sp,
            sp.GetService<IUpstreamAdmissionObserver>(),
            options.Manual
                ? new ManualApprovalGate(
                    sp.GetRequiredService<IApprovalConsole>(),
                    sp.GetRequiredService<ILogger<ManualApprovalGate>>())
                : null));
        builder.Services.AddSingleton(sp => new AccountAuthenticationOrchestrator(
            sp.GetRequiredService<AccountRegistryAccessor>(),
            new DeviceAuthenticationFlow(
                sp.GetRequiredService<RoutedHostingContext>(),
                sp.GetRequiredService<RoutedHostingFactories>(),
                options)));
        builder.Services.AddSingleton(sp => new DashboardAccountsHandler(
            sp.GetRequiredService<AccountRegistryAccessor>(),
            sp.GetRequiredService<AccountAuthenticationOrchestrator>(),
            sp.GetRequiredService<AccountRuntimeTable>(),
            sp.GetRequiredService<DashboardQuotaCache>(),
            timeProvider));
        builder.Services.AddSingleton(sp => new AccountIdentityRefresher(
            sp.GetRequiredService<AccountRuntimeAccessor>(),
            sp.GetRequiredService<IHttpClientFactory>(),
            timeProvider,
            sp.GetRequiredService<ILoggerFactory>()));
        builder.Services.AddSingleton<IAccountIdentityRefresher>(sp => sp.GetRequiredService<AccountIdentityRefresher>());
        builder.Services.AddSingleton<IAccountModelRefresher>(sp =>
            new AccountModelRefresher(sp.GetRequiredService<AccountRuntimeAccessor>()));
        builder.Services.AddSingleton(sp => new DashboardMetadataRefresher(
            new DashboardMetadataRefreshDependencies(
                sp.GetRequiredService<IAccountIdentityRefresher>(),
                sp.GetRequiredService<IAccountModelRefresher>()),
            sp.GetRequiredService<AccountRuntimeAccessor>(),
            timeProvider));
        builder.Services.AddSingleton(sp => new DashboardRefreshHandler(
            sp.GetRequiredService<AccountRegistryAccessor>(),
            sp.GetRequiredService<DashboardMetadataRefresher>(),
            sp.GetRequiredService<DashboardQuotaCache>(),
            timeProvider));
        builder.Services.AddSingleton(sp => new DashboardM365Handler(
            sp.GetRequiredService<AccountRegistryAccessor>(),
            sp.GetRequiredService<AccountRuntimeTable>(),
            options => M365BrokerCredential.Create(sp, options),
            timeProvider,
            options));
        // Built eagerly so a malformed embedded manifest is a controlled startup failure, not a
        // per-request 500. A build without `artifacts/ui` yields the empty index (the 503 path).
        DashboardAssetIndex dashboardAssets = DashboardAssetIndex.FromAssembly(typeof(GhcpApplication).Assembly);
        builder.Services.AddSingleton(dashboardAssets);
        builder.Services.AddSingleton(sp => new DashboardShellHandler(sp.GetRequiredService<DashboardAssetIndex>()));

        configureBuilder?.Invoke(builder);
        WebApplication app = builder.Build();

        RoutedHostingFactories hostingFactories = app.Services.GetRequiredService<RoutedHostingFactories>();
        RoutedHostingContext hostingContext = app.Services.GetRequiredService<RoutedHostingContext>();
        var startup = new RoutedAccountStartup(hostingContext, hostingFactories);
        AccountRuntimeAccessor runtimeAccessor = app.Services.GetRequiredService<AccountRuntimeAccessor>();
        AccountRuntimeTable runtimeTable = app.Services.GetRequiredService<AccountRuntimeTable>();
        try
        {
            if (routed is not null)
            {
                await startup.BuildRoutedAsync(routed, options, runtimeAccessor, runtimeTable, cancellationToken);
            }
            else
            {
                var legacy = new RoutedLegacyRuntime(
                    app.Services.GetRequiredService<CopilotBearerSource>(),
                    app.Services.GetRequiredService<ModelCatalogCache>(),
                    app.Services.GetRequiredService<UpstreamAdmissionQueue>(),
                    app.Services.GetRequiredService<UpstreamDispatcher>(),
                    legacyGitHubLogin);
                await startup.BuildLegacyAsync(options, legacy, runtimeAccessor, runtimeTable, cancellationToken);
            }

            // The probe result is published the moment it resolves (the publication wrapping at the top
            // of this method), so account startup above overlaps the network probe instead of waiting
            // for it. Awaiting the task here only enforces its deadline and surfaces a probe failure
            // before the host binds.
            if (editorVersionTask is not null)
            {
                await editorVersionTask.ConfigureAwait(false);
            }
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        AccountAuthenticationOrchestrator accountOrchestrator =
            app.Services.GetRequiredService<AccountAuthenticationOrchestrator>();
        app.Lifetime.ApplicationStopped.Register(() =>
        {
            accountOrchestrator.StopAsync().GetAwaiter().GetResult();
            foreach (AccountRuntime runtime in runtimeTable.Runtimes.Values)
            {
                runtime.ResponsesEmulator?.Dispose();
            }

            if (routed is not null)
            {
                foreach (AccountRuntime runtime in runtimeTable.Runtimes.Values)
                {
                    if (runtime.Bearer is IAsyncDisposable disposable)
                    {
                        disposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    }
                }
            }
        });

        var drainTracker = new ShutdownDrainTracker(shutdownTimeout, timeProvider, consoleError);
        RegisterShutdownMessages(app, consoleOut, drainTracker);
        app.Lifetime.ApplicationStopped.Register(drainTracker.Dispose);
        app.Use((context, next) =>
            AccountRoutingSelectionMiddleware.InvokeAsync(context, next, runtimeTable, runtimeAccessor));
        RequestCorrelationAccessor correlationAccessor = app.Services.GetRequiredService<RequestCorrelationAccessor>();
        RequestCorrelationMiddleware correlationMiddleware = app.Services.GetRequiredService<RequestCorrelationMiddleware>();
        app.Use((context, next) => correlationMiddleware.InvokeAsync(context, next));
        RequestActivityStore activityStore = app.Services.GetRequiredService<RequestActivityStore>();
        RequestActivityAccessor activityAccessor = app.Services.GetRequiredService<RequestActivityAccessor>();
        RequestConsoleLogWriter consoleLogWriter = app.Services.GetRequiredService<RequestConsoleLogWriter>();
        app.Use((context, next) => RequestActivityMiddleware.InvokeAsync(
            context,
            next,
            activityStore,
            activityAccessor,
            correlationAccessor,
            consoleLogWriter,
            runtimeTable,
            runtimeAccessor));
        app.Use((context, next) =>
            M365TargetGateMiddleware.InvokeAsync(context, next, runtimeAccessor));
        var loopbackCors = new LoopbackCorsMiddleware();
        app.Use((context, next) => loopbackCors.InvokeAsync(context, next));
        app.Use(async (context, next) =>
        {
            using IDisposable registration = drainTracker.TrackRequest(context);
            string rawPath = RequestTargetPath.Extract(
                context.Features.Get<IHttpRequestFeature>()?.RawTarget,
                context.Request.Path.Value ?? string.Empty);
            string decodedPath = context.Request.Path.Value ?? string.Empty;
            if (IsNonCanonicalGenerativePath(rawPath, decodedPath, context.Request.Method))
            {
                await UnknownRouteEndpoint.WriteNotFoundAsync(context, rawPath);
                return;
            }

            await next(context);
            if (context.Response.StatusCode == StatusCodes.Status405MethodNotAllowed
                && !context.Response.HasStarted
                && IsGenerativePath(rawPath, context.Request.Method))
            {
                context.Response.Headers.Remove("allow");
                await UnknownRouteEndpoint.WriteNotFoundAsync(context, rawPath);
            }
        });
        if (options.RuntimeStats)
        {
            RuntimeStatsEndpoint.Map(app);
        }

        GhcpEndpointMap.Map(app);
        return app;
    }

    /// <summary>
    /// Publishes the startup probe's result into <paramref name="options"/> as soon as it resolves and
    /// returns the same value, so a later await still surfaces a probe failure.
    /// </summary>
    private static async Task<string> PublishEditorVersionAsync(GhcpRuntimeOptions options, Task<string> probe)
    {
        string version = await probe.ConfigureAwait(false);
        options.SetResolvedEditorVersion(version);
        return version;
    }

    private static TimeSpan ConfiguredDuration(long seconds) =>
        seconds > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond
            ? TimeSpan.MaxValue
            : TimeSpan.FromTicks(seconds * TimeSpan.TicksPerSecond);

    public static string BuildUrl(string host, int port)
    {
        string formatted = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
        return $"http://{formatted}:{port}";
    }

    private static bool IsGenerativePath(string rawPath, string method)
    {
        return IsCanonicalGenerativeRawPath(TrimTrailingSlash(rawPath), method);
    }

    private static bool IsNonCanonicalGenerativePath(string rawPath, string decodedPath, string method)
    {
        string normalizedRaw = TrimTrailingSlash(rawPath);
        string normalizedDecoded = TrimTrailingSlash(decodedPath);
        bool generativeShape = IsResponsesShape(normalizedDecoded)
            || normalizedDecoded.Equals("/v1/messages", StringComparison.OrdinalIgnoreCase)
            || normalizedDecoded.Equals("/v1/messages/count_tokens", StringComparison.OrdinalIgnoreCase)
            || normalizedDecoded.Equals("/chat/completions", StringComparison.OrdinalIgnoreCase)
            || normalizedDecoded.Equals("/v1/chat/completions", StringComparison.OrdinalIgnoreCase)
            || IsResponsesShape(normalizedRaw)
            || normalizedRaw.Equals("/v1/messages", StringComparison.OrdinalIgnoreCase)
            || normalizedRaw.Equals("/v1/messages/count_tokens", StringComparison.OrdinalIgnoreCase)
            || normalizedRaw.Equals("/chat/completions", StringComparison.OrdinalIgnoreCase)
            || normalizedRaw.Equals("/v1/chat/completions", StringComparison.OrdinalIgnoreCase);
        return generativeShape && !IsCanonicalGenerativeRawPath(normalizedRaw, method);
    }

    private static string TrimTrailingSlash(string path) =>
        path.Length > 1 && path.EndsWith('/') ? path[..^1] : path;

    private static bool IsCanonicalGenerativeRawPath(string normalized, string method) =>
        normalized is "/v1/messages" or "/v1/messages/count_tokens" or "/chat/completions" or "/v1/chat/completions"
        || IsCanonicalResponsesRawPath(normalized, method);

    private static bool IsCanonicalResponsesRawPath(string normalized, string method)
    {
        bool isPost = string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase);
        if (normalized is "/responses" or "/v1/responses")
        {
            return isPost;
        }

        string? rest = null;
        if (normalized.StartsWith("/responses/", StringComparison.Ordinal))
        {
            rest = normalized["/responses/".Length..];
        }
        else if (normalized.StartsWith("/v1/responses/", StringComparison.Ordinal))
        {
            rest = normalized["/v1/responses/".Length..];
        }

        if (string.IsNullOrEmpty(rest))
        {
            return false;
        }

        string[] parts = rest.Split('/');
        if (parts.Length == 1)
        {
            if (parts[0].Length == 0)
            {
                return false;
            }

            if (isPost)
            {
                return string.Equals(parts[0], "input_tokens", StringComparison.Ordinal);
            }

            return string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
                || string.Equals(method, "DELETE", StringComparison.OrdinalIgnoreCase);
        }

        return parts.Length == 2
            && parts[0].Length > 0
            && string.Equals(parts[1], "input_items", StringComparison.Ordinal)
            && string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsResponsesShape(string normalized)
    {
        bool rootPrefix = normalized.StartsWith("/responses", StringComparison.OrdinalIgnoreCase)
            && (normalized.Length == "/responses".Length || normalized["/responses".Length] == '/');
        bool v1Prefix = normalized.StartsWith("/v1/responses", StringComparison.OrdinalIgnoreCase)
            && (normalized.Length == "/v1/responses".Length || normalized["/v1/responses".Length] == '/');
        return rootPrefix || v1Prefix;
    }

    private static void RegisterShutdownMessages(
        WebApplication app,
        TextWriter consoleOut,
        ShutdownDrainTracker drainTracker)
    {
        app.Lifetime.ApplicationStopping.Register(() =>
        {
            drainTracker.MarkStopping();
            consoleOut.WriteLine("Shutting down gracefully...");
        });
    }
}
