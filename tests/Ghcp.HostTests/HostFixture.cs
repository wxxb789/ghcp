using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Hosting;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

public static class HostFixture
{
    public const string GitHubApiHost = "github.api.test";

    public const string CopilotApiHost = "copilot.api.test";

    public static string RepoRoot()
    {
        DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("repository root not found above " + AppContext.BaseDirectory);
    }

    public static string ScenariosDirectory() => Path.Combine(RepoRoot(), "bench", "scenarios");

    public static GhcpRuntimeOptions GhcpOptions(Func<HttpMessageHandler> primaryHandler) =>
        new()
        {
            Host = "127.0.0.1",
            Port = 4141,
            GitHubToken = MockExpectations.GitHubToken,
            GitHubApiBaseUrl = new Uri($"https://{GitHubApiHost}/"),
            CopilotPrimaryHandler = () => new MockBaseGuard(primaryHandler()),
        };

    public static async Task<(WebApplication App, TestServer Server, MockStreamGate Gate)> StartMockAsync(
        int? tokenStatus = null,
        int? errorStatus = null,
        string? captureDirectory = null,
        string? tokenBody = null,
        bool holdStream = false,
        string? apiBaseOverride = null)
    {
        var options = new MockUpstreamOptions
        {
            Port = 4141,
            ScenariosDirectory = ScenariosDirectory(),
            TokenStatus = tokenStatus,
            TokenBody = tokenBody,
            ErrorStatus = errorStatus,
            HoldStreamUntilReleased = holdStream,
            ApiBaseOverride = apiBaseOverride ?? $"https://{CopilotApiHost}",
            CaptureDirectory = captureDirectory ?? Environment.GetEnvironmentVariable("GHCP_MOCK_CAPTURE_DIR"),
        };

        WebApplication app = MockUpstreamApplication.Create(options, builder => builder.WebHost.UseTestServer());
        await app.StartAsync();
        TestServer server = (TestServer)app.Services.GetRequiredService<IServer>();
        return (app, server, app.Services.GetRequiredService<MockStreamGate>());
    }

    public static async Task<TestApp> StartAsync(
        int? errorStatus = null,
        bool refuseChat = false,
        string? captureDirectory = null,
        bool holdStream = false)
    {
        (WebApplication mockApp, TestServer mockServer, MockStreamGate gate) = await StartMockAsync(
            tokenStatus: null,
            errorStatus: errorStatus,
            captureDirectory: captureDirectory,
            holdStream: holdStream);

        try
        {
            Func<HttpMessageHandler> primaryHandler = refuseChat
                ? () => new RefusedChatHandler(mockServer.CreateHandler())
                : mockServer.CreateHandler;

            WebApplication ghcp = await GhcpApplication.CreateAsync(
                GhcpOptions(primaryHandler),
                builder => builder.WebHost.UseTestServer(),
                CancellationToken.None);

            await ghcp.StartAsync();
            return new TestApp(ghcp, mockApp, ghcp.GetTestClient(), ScenariosDirectory(), gate);
        }
        catch
        {
            await StopAsync(mockApp);
            throw;
        }
    }

    public static async Task StopAsync(WebApplication app)
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }
}
