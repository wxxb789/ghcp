using Ghcp.Features.ChatCompletions;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.Health;
using Ghcp.Features.Messages;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.ModelsList;
using Ghcp.Features.TokenStatus;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UsageStatus;
using Ghcp.Kernel.UpstreamCredentials;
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
        builder.Logging.SetMinimumLevel(options.Verbose ? LogLevel.Debug : LogLevel.Warning);
        builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = shutdownTimeout);

        builder.Services.AddSingleton(timeProvider);
        builder.Services.AddSingleton(options);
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
        builder.Services.AddSingleton(
            sp => new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>(), options.EditorVersion));
        builder.Services.AddSingleton(
            sp => CopilotUsageClient.FromOptions(options, sp.GetRequiredService<UpstreamDispatcher>()));
        builder.Services.AddSingleton<ModelCatalogCache>();
        builder.Services.AddSingleton(sp =>
            sp.GetRequiredService<GhcpRuntimeOptions>().ModelFallback ?? ModelFallbackSelection.CreateDefault());
        builder.Services.AddSingleton<ModelResolver>();
        builder.Services.AddSingleton<GenerativePipelineRunner>();
        builder.Services.AddSingleton<ChatCompletionsHandler>();
        builder.Services.AddSingleton<MessagesHandler>();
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
            if (IsNonCanonicalGenerativePath(context.Request.Path))
            {
                await UnknownRouteEndpoint.WriteNotFoundAsync(context);
                return;
            }

            await next(context);
            if (context.Response.StatusCode == StatusCodes.Status405MethodNotAllowed
                && !context.Response.HasStarted
                && IsGenerativePath(context.Request.Path))
            {
                context.Response.Headers.Remove("allow");
                await UnknownRouteEndpoint.WriteNotFoundAsync(context);
            }
        });
        GhcpEndpointMap.Map(app);
        return app;
    }

    public static string BuildUrl(string host, int port)
    {
        string formatted = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
        return $"http://{formatted}:{port}";
    }

    private static bool IsGenerativePath(PathString path)
    {
        string value = path.Value ?? string.Empty;
        string normalized = value.Length > 1 && value.EndsWith('/') ? value[..^1] : value;
        return IsOrdinalGenerativePath(normalized);
    }

    private static bool IsNonCanonicalGenerativePath(PathString path)
    {
        string value = path.Value ?? string.Empty;
        string normalized = value.Length > 1 && value.EndsWith('/') ? value[..^1] : value;
        return !IsOrdinalGenerativePath(normalized)
            && (normalized.Equals("/v1/messages", StringComparison.OrdinalIgnoreCase)
                || normalized.Equals("/chat/completions", StringComparison.OrdinalIgnoreCase)
                || normalized.Equals("/v1/chat/completions", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsOrdinalGenerativePath(string normalized) =>
        normalized is "/v1/messages" or "/chat/completions" or "/v1/chat/completions";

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
