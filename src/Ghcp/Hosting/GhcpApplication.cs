using Ghcp.Features.ChatCompletions;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.Hosting;

public static class GhcpApplication
{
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

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(BuildUrl(options.Host, options.Port));
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        builder.Services.AddSingleton(timeProvider);
        CopilotHttpClientSetup.AddGitHubClient(builder.Services, options.PrimaryHandlerFactory);
        CopilotHttpClientSetup.AddCopilotClient(builder.Services, options.PrimaryHandlerFactory);
        builder.Services.AddSingleton(sp => new CopilotBearerSource(
            options.GitHubApiBaseUrl,
            options.GitHubToken,
            accountType,
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<TimeProvider>(),
            options.ShowToken,
            consoleOut,
            sp.GetRequiredService<ILogger<CopilotBearerSource>>()));
        builder.Services.AddSingleton<IUpstreamBearerSource>(sp => sp.GetRequiredService<CopilotBearerSource>());
        builder.Services.AddSingleton<UpstreamDispatcher>();
        builder.Services.AddSingleton<GenerativePipelineRunner>();
        builder.Services.AddSingleton<ChatCompletionsHandler>();

        configureBuilder?.Invoke(builder);
        WebApplication app = builder.Build();

        try
        {
            CopilotBearerSource bearerSource = app.Services.GetRequiredService<CopilotBearerSource>();
            await bearerSource.InitializeAsync(cancellationToken);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        GhcpEndpointMap.Map(app);
        return app;
    }

    public static string BuildUrl(string host, int port)
    {
        string formatted = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
        return $"http://{formatted}:{port}";
    }
}
