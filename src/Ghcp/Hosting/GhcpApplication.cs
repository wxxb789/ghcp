using Ghcp.Features.ChatCompletions;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.Health;
using Ghcp.Features.Messages;
using Ghcp.Features.MessagesCountTokens;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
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

    public static async Task<WebApplication> CreateAsync(
        GhcpRuntimeOptions options,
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
        AddRequestGuard(builder.Services, options);
        CopilotHttpClientSetup.AddUpstreamClients(
            builder.Services,
            options.PrimaryHandlerFactory,
            options.UpstreamProxy,
            options.ConfigureSocketsHandler,
            options.TrustAnchors);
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
        builder.Services.AddSingleton(new ResponsesShapingOptions(
            options.UseFunctionApplyPatch,
            options.ResponsesChatCompletionsFallback));
        builder.Services.AddSingleton(options.OverloadFallbacks);
        builder.Services.AddSingleton(
            sp => CopilotUsageClient.FromOptions(options, sp.GetRequiredService<UpstreamDispatcher>()));
        builder.Services.AddSingleton<ModelCatalogCache>();
        builder.Services.AddSingleton(sp =>
            sp.GetRequiredService<GhcpRuntimeOptions>().ModelFallback ?? ModelFallbackSelection.CreateDefault());
        builder.Services.AddSingleton<ModelResolver>();
        builder.Services.AddSingleton<GenerativePipelineRunner>();
        builder.Services.AddSingleton<ChatCompletionsHandler>();
        builder.Services.AddSingleton<MessagesHandler>();
        builder.Services.AddSingleton<MessagesCountTokensHandler>();
        builder.Services.AddSingleton<ResponsesHandler>();
        builder.Services.AddSingleton<ResponsesResourcesHandler>();
        builder.Services.AddSingleton<ModelsListHandler>();
        builder.Services.AddSingleton<TokenStatusHandler>();
        builder.Services.AddSingleton<UsageStatusHandler>();
        builder.Services.AddSingleton<HealthHandler>();

        configureBuilder?.Invoke(builder);
        WebApplication app = builder.Build();

        try
        {
            CopilotBearerSource bearerSource = app.Services.GetRequiredService<CopilotBearerSource>();
            await bearerSource.InitializeAsync(cancellationToken);
            await app.Services.GetRequiredService<ModelCatalogCache>().InitializeAsync(cancellationToken);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        var drainTracker = new ShutdownDrainTracker(shutdownTimeout, timeProvider, consoleError);
        RegisterShutdownMessages(app, consoleOut, drainTracker);
        app.Lifetime.ApplicationStopped.Register(drainTracker.Dispose);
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

    private static void AddRequestGuard(IServiceCollection services, GhcpRuntimeOptions options)
    {
        if (options.Manual)
        {
            // The prompt has its own writer: a host-injected diagnostic console error must not
            // replace the fail-closed standard error the approval console defaults to.
            PlatformRegistration.AddGhcpApprovalConsole(services, options.ApprovalConsoleError);
        }

        if (options.RateLimitSeconds > 0 || options.Manual)
        {
            services.AddSingleton<IRequestGuard>(sp => new RequestGuardChain(
                options.RateLimitSeconds > 0 ? new RequestRateLimiter(
                    options.RateLimitSeconds,
                    options.Wait,
                    sp.GetRequiredService<TimeProvider>(),
                    sp.GetRequiredService<ILogger<RequestRateLimiter>>()) : null,
                options.Manual ? new ManualApprovalGate(
                    sp.GetRequiredService<IApprovalConsole>(),
                    sp.GetRequiredService<ILogger<ManualApprovalGate>>()) : null));
        }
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
