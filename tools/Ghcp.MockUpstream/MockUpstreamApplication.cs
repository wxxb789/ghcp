using Microsoft.Extensions.Logging;

namespace Ghcp.MockUpstream;

public static class MockUpstreamApplication
{
    public static WebApplication Create(
        MockUpstreamOptions options,
        Action<WebApplicationBuilder>? configureBuilder)
    {
        ArgumentNullException.ThrowIfNull(options);

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(BuildUrl(options.Port));
        configureBuilder?.Invoke(builder);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(MockScenarioStore.Load(options.ScenariosDirectory));
        builder.Services.AddSingleton(new MockControlState(
            options.ErrorStatus,
            options.TokenStatus,
            options.UserStatus,
            options.DeviceScript));
        builder.Services.AddSingleton(new MockStreamGate());
        builder.Services.AddSingleton(new MockModelsGate());
        builder.Services.AddSingleton(new MockCaptureWriter(options.CaptureDirectory));

        MockConnectProxy? proxy = null;
        if (options.ConnectProxyPort is int proxyPort)
        {
            string logPath = options.ProxyLogPath ?? DefaultProxyLogPath(options, proxyPort);
            proxy = MockConnectProxy.Start(proxyPort, logPath);
            builder.Services.AddSingleton(proxy);
        }

        WebApplication app = builder.Build();
        if (proxy is not null)
        {
            app.Lifetime.ApplicationStopping.Register(() => _ = proxy.DisposeAsync().AsTask());
        }

        MockEndpointMap.Map(app);
        return app;
    }

    public static string BuildUrl(int port) => $"http://127.0.0.1:{port}";

    private static string DefaultProxyLogPath(MockUpstreamOptions options, int port)
    {
        if (!string.IsNullOrEmpty(options.CaptureDirectory))
        {
            return Path.Combine(options.CaptureDirectory, "proxy.jsonl");
        }

        return Path.Combine(Path.GetTempPath(), $"ghcp-mock-proxy-{port}.jsonl");
    }
}
