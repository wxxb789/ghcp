using System.Net;

namespace Ghcp.Features.UpstreamDispatch;

public static class CopilotHttpClientSetup
{
    public const string ClientName = "copilot";

    public const string GitHubClientName = "github";

    public static void AddCopilotClient(IServiceCollection services, Func<HttpMessageHandler>? primaryHandlerFactory) =>
        Add(
            services,
            ClientName,
            client =>
            {
                client.Timeout = Timeout.InfiniteTimeSpan;
                client.DefaultRequestVersion = HttpVersion.Version20;
                client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
            },
            primaryHandlerFactory);

    public static void AddGitHubClient(IServiceCollection services, Func<HttpMessageHandler>? primaryHandlerFactory) =>
        Add(services, GitHubClientName, client => client.Timeout = Timeout.InfiniteTimeSpan, primaryHandlerFactory);

    // Handler lifetime is infinite so the connection pool owns recycling (PooledConnectionLifetime); the
    // default two-minute handler lifetime would dispose the pool before it rotates a connection.
    private static void Add(
        IServiceCollection services,
        string name,
        Action<HttpClient> configure,
        Func<HttpMessageHandler>? primaryHandlerFactory) =>
        services
            .AddHttpClient(name, configure)
            .ConfigurePrimaryHttpMessageHandler(() => primaryHandlerFactory?.Invoke() ?? CreateSocketsHandler())
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);

    private static SocketsHttpHandler CreateSocketsHandler() =>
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
