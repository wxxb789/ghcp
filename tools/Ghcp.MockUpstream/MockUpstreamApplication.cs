using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Ghcp.MockUpstream;

public static class MockUpstreamApplication
{
    public static WebApplication Create(
        MockUpstreamOptions options,
        Action<WebApplicationBuilder>? configureBuilder,
        X509Certificate2? tlsLeaf = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(BuildUrl(options.Port));
        if (options.TlsPort is int tlsPort)
        {
            ArgumentNullException.ThrowIfNull(tlsLeaf);
            builder.WebHost.ConfigureKestrel(server =>
            {
                server.Listen(IPAddress.Loopback, options.Port);
                server.Listen(IPAddress.Loopback, tlsPort, listener => listener.UseHttps(tlsLeaf));
            });
        }

        configureBuilder?.Invoke(builder);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        builder.Services.AddSingleton(options);

        if (options.MessagesScriptPath is string messagesScript)
        {
            builder.Services.AddSingleton(MockMessagesScript.Load(messagesScript));
            builder.Services.AddSingleton(new MockIgnoredWriter(options.CaptureDirectory));
        }

        builder.Services.AddSingleton(MockScenarioStore.Load(options.ScenariosDirectory));
        builder.Services.AddSingleton(new MockControlState(
            options.ErrorStatus,
            options.TokenStatus,
            options.UserStatus,
            options.DeviceScript,
            options.Accounts));
        builder.Services.AddSingleton(new MockStreamGate());
        builder.Services.AddSingleton(new MockModelsGate());
        builder.Services.AddSingleton(new MockCaptureWriter(options.CaptureDirectory, options.MirrorCaptureDirectory));
        builder.Services.AddSingleton(new MockNuGetFeed(options));

        MockConnectProxy? proxy = null;
        if (options.ConnectProxyPort is int proxyPort)
        {
            string logPath = options.ProxyLogPath ?? DefaultProxyLogPath(options, proxyPort);
            proxy = MockConnectProxy.Start(proxyPort, logPath, requiredSocksCredentials: options.RequiredSocksCredentials);
            builder.Services.AddSingleton(proxy);
        }

        WebApplication app = builder.Build();

        MockTlsFront? tlsFront = null;
        if (options.TlsFrontPort is int tlsFrontPort)
        {
            string frontDirectory = options.TlsFrontDirectory
                ?? throw new InvalidOperationException("--tls-front requires --tls-dir");
            tlsFront = MockTlsFront.Start(
                tlsFrontPort,
                frontDirectory,
                () => MockPort(app),
                options.TimeProvider);
        }

        if (options.MessagesScriptPath is not null)
        {
            // The script mode is terminal: the endpoint map below never sees a request.
            app.Use(MockMessagesScript.ServeAsync);
        }

        if (proxy is not null)
        {
            app.Lifetime.ApplicationStopping.Register(() => _ = proxy.DisposeAsync().AsTask());
        }

        if (tlsFront is not null)
        {
            app.Lifetime.ApplicationStopping.Register(() => _ = tlsFront.DisposeAsync().AsTask());
        }

        MockEndpointMap.Map(app);
        return app;
    }

    public static string BuildUrl(int port) => $"http://127.0.0.1:{port}";

    private static int MockPort(WebApplication app)
    {
        IServerAddressesFeature addresses = app.Services
            .GetRequiredService<IServer>()
            .Features
            .Get<IServerAddressesFeature>()!;
        foreach (string address in addresses.Addresses)
        {
            if (Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) && uri.Port > 0)
            {
                return uri.Port;
            }
        }

        throw new InvalidOperationException("mock listener has no bound address");
    }

    private static string DefaultProxyLogPath(MockUpstreamOptions options, int port)
    {
        if (!string.IsNullOrEmpty(options.CaptureDirectory))
        {
            return Path.Combine(options.CaptureDirectory, "proxy.jsonl");
        }

        return Path.Combine(Path.GetTempPath(), $"ghcp-mock-proxy-{port}.jsonl");
    }
}
