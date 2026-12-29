using System.Net;
using Ghcp.Platform;

namespace Ghcp.Features.UpstreamDispatch;

public static partial class CopilotHttpClientSetup
{
    public const string ClientName = "copilot";

    public const string GitHubClientName = "github";

    public const string NuGetClientName = "nuget";
    public const string EditorVersionClientName = "editor-version";

    /// <summary>A direct loopback client for selfcheck probes: no proxy, bounded timeout.</summary>
    public static HttpClient CreateSelfcheckLoopbackClient()
    {
        var handler = new SocketsHttpHandler { UseProxy = false };
        return new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(5) };
    }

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
        Add(services, NuGetClientName, client => client.Timeout = TimeSpan.FromSeconds(120),
            primaryHandlerFactory, proxy, configureSocketsHandler, trustAnchors);
        // ui-e2e only: the implementation file compiles only for -p:GhcpE2eSeams=true.
        AddE2eSeams(services);
        services.AddSingleton<MsalRuntimeHttpClient>(provider =>
        {
            var factory = provider.GetRequiredService<IHttpClientFactory>();
            return () => factory.CreateClient(CopilotHttpClientSetup.NuGetClientName);
        });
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
            {
                HttpMessageHandler primary = primaryHandlerFactory?.Invoke()
                    ?? CreateSocketsHandler(proxy, configureSocketsHandler, trustAnchors);
                if (name == NuGetClientName)
                {
                    DisableAutomaticRedirects(primary);
                }

                return primary;
            })
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);

    /// <summary>
    /// ui-e2e only: implemented by `CopilotHttpClientSetup.E2eSeams.cs`, which the project compiles
    /// only for `-p:GhcpE2eSeams=true`; a release build removes the call and its arguments.
    /// </summary>
    static partial void AddE2eSeams(IServiceCollection services);

    private static void DisableAutomaticRedirects(HttpMessageHandler handler)
    {
        while (handler is DelegatingHandler { InnerHandler: { } inner })
        {
            handler = inner;
        }

        // A custom terminal handler must return redirect responses to the caller unchanged.
        switch (handler)
        {
            case SocketsHttpHandler sockets:
                sockets.AllowAutoRedirect = false;
                break;
            case HttpClientHandler http:
                http.AllowAutoRedirect = false;
                break;
        }
    }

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
