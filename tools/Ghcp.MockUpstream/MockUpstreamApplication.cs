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
        configureBuilder?.Invoke(builder);
        builder.WebHost.UseUrls(BuildUrl(options.Port));
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(MockScenarioStore.Load(options.ScenariosDirectory));
        builder.Services.AddSingleton(new MockControlState(
            options.ErrorStatus,
            options.TokenStatus,
            options.UserStatus,
            options.DeviceScript));
        builder.Services.AddSingleton(new MockStreamGate());
        builder.Services.AddSingleton(new MockCaptureWriter(options.CaptureDirectory));

        WebApplication app = builder.Build();
        MockEndpointMap.Map(app);
        return app;
    }

    public static string BuildUrl(int port) => $"http://127.0.0.1:{port}";
}
