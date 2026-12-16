using Ghcp.Features.ChatCompletions;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.Health;
using Ghcp.Features.ModelCatalog;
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
        CopilotHttpClientSetup.AddGitHubClient(builder.Services, options.PrimaryHandlerFactory, options.UpstreamProxy);
        CopilotHttpClientSetup.AddCopilotClient(builder.Services, options.PrimaryHandlerFactory, options.UpstreamProxy);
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
        builder.Services.AddSingleton<GenerativePipelineRunner>();
        builder.Services.AddSingleton<ChatCompletionsHandler>();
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

        RegisterShutdownMessages(app, shutdownTimeout, timeProvider, consoleOut, consoleError);
        GhcpEndpointMap.Map(app);
        return app;
    }

    public static string BuildUrl(string host, int port)
    {
        string formatted = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
        return $"http://{formatted}:{port}";
    }

    private static void RegisterShutdownMessages(
        WebApplication app,
        TimeSpan shutdownTimeout,
        TimeProvider timeProvider,
        TextWriter consoleOut,
        TextWriter consoleError)
    {
        long stoppingTimestamp = 0;

        app.Lifetime.ApplicationStopping.Register(() =>
        {
            stoppingTimestamp = timeProvider.GetTimestamp();
            consoleOut.WriteLine("Shutting down gracefully...");
        });

        app.Lifetime.ApplicationStopped.Register(() =>
        {
            if (timeProvider.GetElapsedTime(stoppingTimestamp) >= shutdownTimeout)
            {
                consoleError.WriteLine(
                    "ghcp: warning: shutdown timed out after "
                    + shutdownTimeout.TotalSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                    + " s; aborted in-flight requests.");
            }
        });
    }
}
