using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Hosting;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

public static class HostFixture
{
    private static readonly HashSet<int> HandedOutPorts = [];

    public const string GitHubApiHost = "github.api.test";

    public const string CopilotApiHost = "copilot.api.test";

    public const string EditorApiHost = "editor.api.test";

    /// <summary>The editor-version URL every HostTest resolves against; the mock serves it.</summary>
    public const string EditorVersionUrl = "https://" + EditorApiHost + "/__mock/editor-version";

    public static int FindFreePort()
    {
        lock (HandedOutPorts)
        {
            while (true)
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                listener.Stop();

                if (HandedOutPorts.Add(port))
                {
                    return port;
                }
            }
        }
    }

    public static string NewTempDirectory(string prefix)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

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

    public static GhcpRuntimeOptions GhcpOptions(
        Func<HttpMessageHandler> primaryHandler,
        string editorVersion = CopilotHeaders.FallbackEditorVersion,
        bool useFunctionApplyPatch = true) =>
        GhcpOptions(new Uri($"https://{GitHubApiHost}/"), primaryHandler, editorVersion, useFunctionApplyPatch);

    public static GhcpRuntimeOptions GhcpOptions(
        Uri gitHubApiBaseUrl,
        Func<HttpMessageHandler> primaryHandler,
        string editorVersion = CopilotHeaders.FallbackEditorVersion,
        bool useFunctionApplyPatch = true) =>
        new()
        {
            Host = "127.0.0.1",
            Port = 4141,
            GitHubToken = MockCredentials.GitHubToken,
            GitHubApiBaseUrl = gitHubApiBaseUrl,
            EditorVersion = editorVersion,
            ModelFallback = ModelFallbackSelection.CreateDefault(),
            UseFunctionApplyPatch = useFunctionApplyPatch,
            PrimaryHandlerFactory = () => new MockBaseGuard(primaryHandler()),
        };

    public static async Task<HttpResponseMessage> PostChatAsync(HttpClient client, string path, byte[] body)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    public static async Task<(WebApplication App, TestServer Server, MockStreamGate Gate)> StartMockAsync(
        int? tokenStatus = null,
        int? errorStatus = null,
        string? captureDirectory = null,
        string? tokenBody = null,
        bool holdStream = false,
        string? apiBaseOverride = null,
        string? modelsBody = null)
    {
        string? runCaptureDirectory = Environment.GetEnvironmentVariable("GHCP_MOCK_CAPTURE_DIR");

        var options = new MockUpstreamOptions
        {
            Port = 4141,
            ScenariosDirectory = ScenariosDirectory(),
            TokenStatus = tokenStatus,
            TokenBody = tokenBody,
            ErrorStatus = errorStatus,
            HoldStreamUntilReleased = holdStream,
            ApiBaseOverride = apiBaseOverride ?? $"https://{CopilotApiHost}",
            CaptureDirectory = captureDirectory ?? runCaptureDirectory,
            MirrorCaptureDirectory = captureDirectory is null ? null : runCaptureDirectory,
        };

        WebApplication app = MockUpstreamApplication.Create(options, builder => builder.WebHost.UseTestServer());
        await app.StartAsync();
        if (modelsBody is not null)
        {
            app.Services.GetRequiredService<MockControlState>().SetModelsBody(modelsBody);
        }

        TestServer server = (TestServer)app.Services.GetRequiredService<IServer>();
        return (app, server, app.Services.GetRequiredService<MockStreamGate>());
    }

    public static async Task<TestApp> StartAsync(
        int? errorStatus = null,
        bool refuseChat = false,
        string? captureDirectory = null,
        bool holdStream = false,
        string? modelsBody = null,
        Func<HttpMessageHandler, HttpMessageHandler>? wrapPrimary = null,
        string editorVersion = CopilotHeaders.FallbackEditorVersion,
        bool useFunctionApplyPatch = true)
    {
        (WebApplication mockApp, TestServer mockServer, MockStreamGate gate) = await StartMockAsync(
            tokenStatus: null,
            errorStatus: errorStatus,
            captureDirectory: captureDirectory,
            holdStream: holdStream,
            modelsBody: modelsBody);

        try
        {
            Func<HttpMessageHandler> primaryHandler = refuseChat
                ? () => new RefusedChatHandler(mockServer.CreateHandler())
                : mockServer.CreateHandler;
            if (wrapPrimary is not null)
            {
                Func<HttpMessageHandler> inner = primaryHandler;
                primaryHandler = () => wrapPrimary(inner());
            }

            WebApplication ghcp = await GhcpApplication.CreateAsync(
                GhcpOptions(primaryHandler, editorVersion, useFunctionApplyPatch),
                builder =>
                {
                    builder.WebHost.UseTestServer();
                    builder.Services.AddSingleton<IStartupFilter, TestServerRawTargetStartupFilter>();
                },
                CancellationToken.None);

            await ghcp.StartAsync();
            return new TestApp(
                ghcp,
                mockApp,
                ghcp.GetTestClient(),
                ScenariosDirectory(),
                gate,
                new RemoteIpAccessor(),
                mockApp.Services.GetRequiredService<MockControlState>(),
                mockServer.CreateClient());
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
