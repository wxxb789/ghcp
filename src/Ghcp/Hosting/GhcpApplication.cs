using Ghcp.Features.ChatCompletions;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.UpstreamDispatch;

namespace Ghcp.Hosting;

public static class GhcpApplication
{
    public static async Task<WebApplication> CreateAsync(
        GhcpRuntimeOptions options,
        Action<WebApplicationBuilder>? configureBuilder,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);

        CopilotUpstream upstream = await CopilotTokenExchanger.ExchangeAsync(options, cancellationToken);

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        configureBuilder?.Invoke(builder);
        builder.WebHost.UseUrls(BuildUrl(options.Host, options.Port));

        CopilotHttpClientSetup.AddCopilotClient(builder.Services, options.CopilotPrimaryHandler);
        builder.Services.AddSingleton(upstream);
        builder.Services.AddSingleton<UpstreamDispatcher>();
        builder.Services.AddSingleton<ChatCompletionsHandler>();

        WebApplication app = builder.Build();
        GhcpEndpointMap.Map(app);
        return app;
    }

    public static string BuildUrl(string host, int port)
    {
        string formatted = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
        return $"http://{formatted}:{port}";
    }
}
