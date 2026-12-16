using System.Net;

namespace Ghcp.Features.UpstreamDispatch;

public static class CopilotHttpClientSetup
{
    public const string ClientName = "copilot";

    public const string GitHubClientName = "github";

    public static void AddCopilotClient(IServiceCollection services, Func<HttpMessageHandler>? primaryHandlerFactory)
    {
        services
            .AddHttpClient(ClientName, client =>
            {
                client.Timeout = Timeout.InfiniteTimeSpan;
                client.DefaultRequestVersion = HttpVersion.Version20;
                client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
            })
            .ConfigurePrimaryHttpMessageHandler(() => primaryHandlerFactory?.Invoke() ?? CreateSocketsHandler());
    }

    public static void AddGitHubClient(IServiceCollection services, Func<HttpMessageHandler>? primaryHandlerFactory)
    {
        services
            .AddHttpClient(GitHubClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => primaryHandlerFactory?.Invoke() ?? CreateSocketsHandler());
    }

    public static SocketsHttpHandler CreateSocketsHandler() =>
        new()
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(90),
            EnableMultipleHttp2Connections = true,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            UseProxy = false,
        };
}
