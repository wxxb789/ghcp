using System.Net;

namespace Ghcp.Features.UpstreamDispatch;

public static class CopilotHttpClientSetup
{
    public const string ClientName = "copilot";

    public const string GitHubClientName = "github";

    public const string EditorVersionClientName = "editor-version";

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

    // The editor-version probe owns its own 5 s deadline, so the client itself never times out.
    public static void AddEditorVersionClient(
        IServiceCollection services,
        Func<HttpMessageHandler>? primaryHandlerFactory,
        IWebProxy? proxy,
        Action<SocketsHttpHandler>? configureSocketsHandler = null,
        UpstreamTrustAnchors? trustAnchors = null) =>
        Add(
            services,
            EditorVersionClientName,
            client => client.Timeout = Timeout.InfiniteTimeSpan,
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
        AddEditorVersionClient(services, primaryHandlerFactory, proxy, configureSocketsHandler, trustAnchors);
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
                primaryHandlerFactory?.Invoke() ?? CreateSocketsHandler(proxy, configureSocketsHandler, trustAnchors))
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);

    private static SocketsHttpHandler CreateSocketsHandler(
        IWebProxy? proxy,
        Action<SocketsHttpHandler>? configureSocketsHandler,
        UpstreamTrustAnchors? trustAnchors)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(90),
            EnableMultipleHttp2Connections = true,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            // A response the deadline or a client abort ends is disposed unread: never let the
            // handler drain it in the background after the admission slot is already released,
            // because the next request would be admitted while the old connection still drains.
            MaxResponseDrainSize = 0,
            ResponseDrainTimeout = TimeSpan.Zero,
            UseProxy = proxy is not null,
            Proxy = proxy,
        };

        configureSocketsHandler?.Invoke(handler);
        trustAnchors?.Apply(handler);
        return handler;
    }
}
