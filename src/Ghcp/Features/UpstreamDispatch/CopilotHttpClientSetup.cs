using System.Net;
using Ghcp.Platform;

namespace Ghcp.Features.UpstreamDispatch;

public static class CopilotHttpClientSetup
{
    public const string ClientName = "copilot";

    public const string GitHubClientName = "github";

    public const string NuGetClientName = "nuget";

    public static void AddCopilotClient(IServiceCollection services, Func<HttpMessageHandler>? primaryHandlerFactory) =>
        AddCopilotClient(services, primaryHandlerFactory, proxy: null, configureSocketsHandler: null);

    public static void AddCopilotClient(
        IServiceCollection services,
        Func<HttpMessageHandler>? primaryHandlerFactory,
        IWebProxy? proxy,
        Action<SocketsHttpHandler>? configureSocketsHandler = null,
        UpstreamTrustAnchors? trustAnchors = null) =>
        Add(
            services,
            ClientName,
            client =>
            {
                client.Timeout = Timeout.InfiniteTimeSpan;
                client.DefaultRequestVersion = CopilotHttpVersion.Version;
                client.DefaultVersionPolicy = CopilotHttpVersion.VersionPolicy;
            },
            primaryHandlerFactory,
            proxy,
            configureSocketsHandler,
            trustAnchors);

    public static void AddGitHubClient(IServiceCollection services, Func<HttpMessageHandler>? primaryHandlerFactory) =>
        AddGitHubClient(services, primaryHandlerFactory, proxy: null, configureSocketsHandler: null);

    public static void AddGitHubClient(
        IServiceCollection services,
        Func<HttpMessageHandler>? primaryHandlerFactory,
        IWebProxy? proxy,
        Action<SocketsHttpHandler>? configureSocketsHandler = null,
        UpstreamTrustAnchors? trustAnchors = null) =>
        Add(
            services,
            GitHubClientName,
            client => client.Timeout = Timeout.InfiniteTimeSpan,
            primaryHandlerFactory,
            proxy,
            configureSocketsHandler,
            trustAnchors);

    public static void AddUpstreamClients(
        IServiceCollection services,
        Func<HttpMessageHandler>? primaryHandlerFactory,
        IWebProxy? proxy,
        Action<SocketsHttpHandler>? configureSocketsHandler,
        UpstreamTrustAnchors? trustAnchors)
    {
        AddGitHubClient(services, primaryHandlerFactory, proxy, configureSocketsHandler, trustAnchors);
        AddCopilotClient(services, primaryHandlerFactory, proxy, configureSocketsHandler, trustAnchors);
        Add(services, NuGetClientName, client => client.Timeout = TimeSpan.FromSeconds(120),
            primaryHandlerFactory, proxy, configureSocketsHandler, trustAnchors);
        services.AddSingleton<MsalRuntimeHttpClient>(provider =>
        {
            var factory = provider.GetRequiredService<IHttpClientFactory>();
            return () => factory.CreateClient(CopilotHttpClientSetup.NuGetClientName);
        });
    }

    // Handler lifetime is infinite so the connection pool owns recycling (PooledConnectionLifetime); the
    // default two-minute handler lifetime would dispose the pool before it rotates a connection.
    private static void Add(
        IServiceCollection services,
        string name,
        Action<HttpClient> configure,
        Func<HttpMessageHandler>? primaryHandlerFactory,
        IWebProxy? proxy,
        Action<SocketsHttpHandler>? configureSocketsHandler,
        UpstreamTrustAnchors? trustAnchors) =>
        services
            .AddHttpClient(name, configure)
            .ConfigurePrimaryHttpMessageHandler(() =>
                primaryHandlerFactory?.Invoke() ?? CreateSocketsHandler(proxy, configureSocketsHandler, trustAnchors, name))
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);

    private static SocketsHttpHandler CreateSocketsHandler(
        IWebProxy? proxy,
        Action<SocketsHttpHandler>? configureSocketsHandler,
        UpstreamTrustAnchors? trustAnchors,
        string name)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(90),
            EnableMultipleHttp2Connections = true,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            UseProxy = proxy is not null,
            Proxy = proxy,
        };

        configureSocketsHandler?.Invoke(handler);
        if (name == NuGetClientName)
        {
            handler.AllowAutoRedirect = false;
        }

        trustAnchors?.Apply(handler);
        return handler;
    }
}
