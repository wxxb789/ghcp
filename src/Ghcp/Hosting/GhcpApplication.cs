using System.Net;
using Ghcp.Features.ChatCompletions;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.UpstreamDispatch;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Ghcp.Hosting;

public static class GhcpApplication
{
    public static async Task<WebApplication> CreateAsync(
        GhcpRuntimeOptions options,
        Action<WebApplicationBuilder>? configureBuilder,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        configureBuilder?.Invoke(builder);
        builder.WebHost.UseUrls(BuildUrl(options.Host, options.Port));
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        CopilotHttpClientSetup.AddGitHubClient(builder.Services, options.CopilotPrimaryHandler);
        CopilotHttpClientSetup.AddCopilotClient(builder.Services, options.CopilotPrimaryHandler);
        builder.Services.AddSingleton<CopilotUpstreamState>();
        builder.Services.AddSingleton<UpstreamDispatcher>();
        builder.Services.AddSingleton<GenerativePipelineRunner>();
        builder.Services.AddSingleton<ChatCompletionsHandler>();

        WebApplication app = builder.Build();

        try
        {
            CopilotUpstreamState upstream = app.Services.GetRequiredService<CopilotUpstreamState>();

            upstream.Initialize(await CopilotTokenExchanger.ExchangeAsync(
                options,
                app.Services.GetRequiredService<IHttpClientFactory>(),
                cancellationToken));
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
