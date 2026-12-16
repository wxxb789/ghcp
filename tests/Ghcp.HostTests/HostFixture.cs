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
            GitHubToken = "test-github-token",
            GitHubApiBaseUrl = new Uri("http://127.0.0.1:4141/"),
            CopilotPrimaryHandler = primaryHandler,
        };

    public static async Task<(WebApplication App, TestServer Server)> StartMockAsync(
        int? tokenStatus = null,
        int? errorStatus = null,
        string? captureDirectory = null)
    {
        var options = new MockUpstreamOptions
        {
            Port = 4141,
            ScenariosDirectory = ScenariosDirectory(),
            TokenStatus = tokenStatus,
            ErrorStatus = errorStatus,
            CaptureDirectory = captureDirectory ?? Environment.GetEnvironmentVariable("GHCP_MOCK_CAPTURE_DIR"),
        };

        WebApplication app = MockUpstreamApplication.Create(options, builder => builder.WebHost.UseTestServer());
        await app.StartAsync();
        TestServer server = (TestServer)app.Services.GetRequiredService<IServer>();
        return (app, server);
    }

    public static async Task<TestApp> StartAsync(
        int? errorStatus = null,
        bool refuseChat = false,
        string? captureDirectory = null)
    {
        (WebApplication mockApp, TestServer mockServer) = await StartMockAsync(
            tokenStatus: null,
            errorStatus: errorStatus,
            captureDirectory: captureDirectory);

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
            return new TestApp(ghcp, mockApp, ghcp.GetTestClient(), ScenariosDirectory());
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
