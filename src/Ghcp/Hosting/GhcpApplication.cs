using Ghcp.Features.AccountRouting;
using Ghcp.Features.ChatCompletions;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.Health;
using Ghcp.Features.Messages;
using Ghcp.Features.MessagesCountTokens;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.ModelRoutingPolicy;
using Ghcp.Features.ModelsList;
using Ghcp.Features.RequestGuard;
using Ghcp.Features.Responses;
using Ghcp.Features.ResponsesResources;
using Ghcp.Features.TokenStatus;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Features.UsageStatus;
using Ghcp.Kernel.InboundGuard;
using Ghcp.Kernel.RequestTargetPath;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.Kernel.Wire;
using Ghcp.Platform;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Hosting;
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
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);

        TimeProvider timeProvider = options.TimeProvider ?? TimeProvider.System;
        TextWriter consoleOut = options.ConsoleOut ?? Console.Out;
        TextWriter consoleError = options.ConsoleError ?? Console.Error;
        CopilotAccountType accountType = CopilotAccountTypeDefaults.ParseOrDefault(
            options.AccountType,
            warning => consoleError.WriteLine("ghcp: warning: " + warning));
        TimeSpan shutdownTimeout = options.ShutdownTimeout ?? DefaultShutdownTimeout;

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(BuildUrl(options.Host, options.Port));
        if (options.IdleTimeoutSeconds is int idleTimeout)
        {
            builder.WebHost.ConfigureKestrel(server => server.Limits.KeepAliveTimeout = idleTimeout == 0
                ? Timeout.InfiniteTimeSpan
                : TimeSpan.FromSeconds(idleTimeout));
        }

        builder.Logging.SetMinimumLevel(options.Verbose ? LogLevel.Debug : LogLevel.Warning);
        builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = shutdownTimeout);

        builder.Services.AddSingleton(timeProvider);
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
        CopilotHttpClientSetup.AddUpstreamClients(
            builder.Services,
            options.PrimaryHandlerFactory,
            options.UpstreamProxy,
            options.ConfigureSocketsHandler,
            options.TrustAnchors);
        builder.Services.AddSingleton(new ResponsesShapingOptions(
            options.UseFunctionApplyPatch,
            options.ResponsesChatCompletionsFallback,
            options.CrossWireReach));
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
            sp.GetRequiredService<RequestPolicyOptions>()));
        builder.Services.AddSingleton<ChatCompletionsHandler>();
        builder.Services.AddSingleton<MessagesHandler>();
        builder.Services.AddSingleton(sp => new MessagesCountTokensHandler(
            sp.GetRequiredService<ModelResolver>(),
            sp.GetRequiredService<AccountRuntimeAccessor>(),
            sp.GetRequiredService<ModelRoutingOptions>(),
            sp.GetRequiredService<RequestPolicyOptions>()));
        builder.Services.AddSingleton<ResponsesHandler>();
        builder.Services.AddSingleton(sp => new ResponsesResourcesHandler(
            sp.GetRequiredService<AccountRuntimeAccessor>(),
            sp.GetRequiredService<ResponsesShapingOptions>()));
        builder.Services.AddSingleton(sp => new ModelsListHandler(sp.GetRequiredService<AccountRuntimeAccessor>()));
        builder.Services.AddSingleton(sp => new TokenStatusHandler(sp.GetRequiredService<AccountRuntimeAccessor>()));
        builder.Services.AddSingleton(sp => new UsageStatusHandler(sp.GetRequiredService<CopilotUsageClient>()));
        builder.Services.AddSingleton(sp => new HealthHandler(sp.GetRequiredService<AccountRuntimeAccessor>()));
        builder.Services.AddSingleton(sp => new CopilotBearerSource(
            options.GitHubApiBaseUrl,
            options.GitHubToken,
            accountType,
            options.EditorVersion,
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
            options.EditorVersion,
            timeProvider,
            sp.GetRequiredService<UpstreamAdmissionQueue>(),
            new UpstreamRecoveryOptions(
                options.UpstreamQueueMaxRetries,
                TimeSpan.FromSeconds(options.UpstreamRecoveryBudgetSeconds),
                ConfiguredDuration(options.UpstreamQueueBaseDelaySeconds),
                ConfiguredDuration(options.UpstreamQueueMaxDelaySeconds),
                options.UpstreamJitter),
            ConfiguredDuration(options.UpstreamTimeoutSeconds),
            sp.GetRequiredService<ILogger<UpstreamDispatcher>>()));
        builder.Services.AddSingleton<ModelCatalogCache>();

        configureBuilder?.Invoke(builder);
        WebApplication app = builder.Build();

        IHttpClientFactory httpClientFactory = app.Services.GetRequiredService<IHttpClientFactory>();
        ILoggerFactory loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        var hostingFactories = new RoutedHostingFactories(
            queue => new UpstreamDispatcher(
                httpClientFactory,
                options.EditorVersion,
                timeProvider,
                queue,
                new UpstreamRecoveryOptions(
                    options.UpstreamQueueMaxRetries,
                    TimeSpan.FromSeconds(options.UpstreamRecoveryBudgetSeconds),
                    ConfiguredDuration(options.UpstreamQueueBaseDelaySeconds),
                    ConfiguredDuration(options.UpstreamQueueMaxDelaySeconds),
                    options.UpstreamJitter),
                ConfiguredDuration(options.UpstreamTimeoutSeconds),
                loggerFactory.CreateLogger<UpstreamDispatcher>()),
            () => new RequestRateLimiter(
                options.RateLimitSeconds,
                options.Wait,
                timeProvider,
                loggerFactory.CreateLogger<RequestRateLimiter>()));
        var hostingContext = new RoutedHostingContext(
            httpClientFactory,
            loggerFactory,
            timeProvider,
            options.EditorVersion,
            ShowToken: routed is null && options.ShowToken,
            consoleOut,
            app.Services.GetService<IUpstreamAdmissionObserver>(),
            options.Manual
                ? new ManualApprovalGate(
                    app.Services.GetRequiredService<IApprovalConsole>(),
                    app.Services.GetRequiredService<ILogger<ManualApprovalGate>>())
                : null);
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
                    app.Services.GetRequiredService<UpstreamDispatcher>());
                await startup.BuildLegacyAsync(options, legacy, runtimeAccessor, runtimeTable, cancellationToken);
            }
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        if (routed is not null)
        {
            app.Lifetime.ApplicationStopped.Register(() =>
            {
                foreach (AccountRuntime runtime in runtimeTable.Runtimes.Values)
                {
                    if (runtime.Bearer is IAsyncDisposable disposable)
                    {
                        disposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    }
                }
            });
        }

        var drainTracker = new ShutdownDrainTracker(shutdownTimeout, timeProvider, consoleError);
        RegisterShutdownMessages(app, consoleOut, drainTracker);
        app.Lifetime.ApplicationStopped.Register(drainTracker.Dispose);
        app.Use((context, next) =>
            AccountRoutingSelectionMiddleware.InvokeAsync(context, next, runtimeTable, runtimeAccessor));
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
        GhcpEndpointMap.Map(app);
        return app;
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
