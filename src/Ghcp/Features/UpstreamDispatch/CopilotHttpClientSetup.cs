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
        Action<SocketsHttpHandler>? configureSocketsHandler = null) =>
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
            configureSocketsHandler);

    public static void AddGitHubClient(IServiceCollection services, Func<HttpMessageHandler>? primaryHandlerFactory) =>
        AddGitHubClient(services, primaryHandlerFactory, proxy: null, configureSocketsHandler: null);

    public static void AddGitHubClient(
        IServiceCollection services,
        Func<HttpMessageHandler>? primaryHandlerFactory,
        IWebProxy? proxy,
        Action<SocketsHttpHandler>? configureSocketsHandler = null) =>
        Add(
            services,
            GitHubClientName,
            client => client.Timeout = Timeout.InfiniteTimeSpan,
            primaryHandlerFactory,
            proxy,
            configureSocketsHandler);

    // The editor-version probe owns its own 5 s deadline, so the client itself never times out.
    public static void AddEditorVersionClient(
        IServiceCollection services,
        Func<HttpMessageHandler>? primaryHandlerFactory,
        IWebProxy? proxy,
        Action<SocketsHttpHandler>? configureSocketsHandler = null) =>
        Add(
            services,
            EditorVersionClientName,
            client => client.Timeout = Timeout.InfiniteTimeSpan,
            primaryHandlerFactory,
            proxy,
            configureSocketsHandler);

    // Handler lifetime is infinite so the connection pool owns recycling (PooledConnectionLifetime); the
    // default two-minute handler lifetime would dispose the pool before it rotates a connection.
    private static void Add(
        IServiceCollection services,
        string name,
        Action<HttpClient> configure,
        Func<HttpMessageHandler>? primaryHandlerFactory,
        IWebProxy? proxy,
        Action<SocketsHttpHandler>? configureSocketsHandler) =>
        services
            .AddHttpClient(name, configure)
            .ConfigurePrimaryHttpMessageHandler(() =>
                primaryHandlerFactory?.Invoke() ?? CreateSocketsHandler(proxy, configureSocketsHandler))
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);

    private static SocketsHttpHandler CreateSocketsHandler(
        IWebProxy? proxy,
        Action<SocketsHttpHandler>? configureSocketsHandler)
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
        return handler;
    }
}
