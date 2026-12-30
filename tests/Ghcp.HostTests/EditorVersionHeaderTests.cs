using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AuthCommand;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.StartCommand;
using Ghcp.Hosting;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

public sealed class EditorVersionHeaderTests
{
    [Test, Timeout(10_000)]
    public async Task TheTokenExchangeUsageAndChatCarryTheResolvedEditorVersion(CancellationToken ct)
    {
        string captureDirectory = NewTempDirectory();
        var accessor = new RemoteIpAccessor();
        (WebApplication mock, TestServer mockServer, _) = await HostFixture.StartMockAsync(
            captureDirectory: captureDirectory);
        WebApplication ghcp = await GhcpApplication.CreateAsync(
            HostFixture.GhcpOptions(mockServer.CreateHandler, editorVersion: "1.2.3"),
            builder =>
            {
                builder.WebHost.UseTestServer();
                builder.Services.AddSingleton(accessor);
                builder.Services.AddSingleton<IStartupFilter, RemoteIpStartupFilter>();
            },
            ct);
        await ghcp.StartAsync(ct);

        try
        {
            HttpClient client = ghcp.GetTestClient();
            accessor.Address = IPAddress.Loopback;

            byte[] chatRequest = await File.ReadAllBytesAsync(
                Path.Combine(HostFixture.ScenariosDirectory(), "s1", "request.json"),
                ct);
            using HttpResponseMessage chat = await HostFixture.PostChatAsync(client, "/chat/completions", chatRequest);
            await Assert.That((int)chat.StatusCode).IsEqualTo(200);

            foreach (string model in new[] { "claude-opus-5.5", "claude-sonnet-5" })
            {
                using var request = new StringContent(
                    $$"""{"model":"{{model}}","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""",
                    Encoding.UTF8, "application/json");
                using HttpResponseMessage messages = await client.PostAsync("/v1/messages", request, ct);
                await Assert.That((int)messages.StatusCode).IsEqualTo(200);
            }

            using HttpResponseMessage usage = await client.GetAsync("/usage", ct);
            await Assert.That((int)usage.StatusCode).IsEqualTo(200);

            List<EditorVersionCapturedRequest> requests = ReadCapture(captureDirectory);
            foreach (string path in new[]
            {
                MockEndpointMap.TokenPath,
                MockEndpointMap.UsagePath,
                MockEndpointMap.ChatPath,
                MockEndpointMap.MessagesPath,
            })
            {
                EditorVersionCapturedRequest[] matching = requests.Where(entry => entry.Path == path).ToArray();
                await Assert.That(matching.Length).IsEqualTo(path == MockEndpointMap.ChatPath ? 2 : 1);
                foreach (EditorVersionCapturedRequest request in matching)
                {
                    await Assert.That(request.EditorVersion).IsEqualTo("vscode/1.2.3");
                }
            }
        }
        finally
        {
            await ghcp.StopAsync(CancellationToken.None);
            await ghcp.DisposeAsync();
            await HostFixture.StopAsync(mock);
            Directory.Delete(captureDirectory, recursive: true);
        }
    }

    /// <summary>
    /// Account startup overlaps the editor-version probe: an upstream call issued before the probe
    /// resolves carries the fallback version, while the resolved value is published as soon as the probe
    /// completes and before the host serves its first request.
    /// </summary>
    [Test, Timeout(10_000)]
    public async Task ASlowEditorVersionProbeDoesNotDelayStartupAndReachesTheFirstServedRequest(CancellationToken ct)
    {
        string captureDirectory = NewTempDirectory();
        (WebApplication mock, TestServer mockServer, _) = await HostFixture.StartMockAsync(
            captureDirectory: captureDirectory);
        var resolved = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var mockInvoker = new HttpMessageInvoker(mockServer.CreateHandler(), disposeHandler: false);
        WebApplication ghcp = await GhcpApplication.CreateAsync(
            HostFixture.GhcpOptions(
                () => new DelegateHttpHandler(
                    async (request, requestCt) =>
                    {
                        // The token exchange's header is already applied when the request arrives, so
                        // resolving the probe here proves startup did not wait for it.
                        if (request.RequestUri!.AbsolutePath == MockEndpointMap.TokenPath)
                        {
                            resolved.TrySetResult("2.3.4");
                        }

                        return await mockInvoker.SendAsync(request, requestCt);
                    })),
            routed: null,
            builder =>
            {
                builder.WebHost.UseTestServer();
            },
            ct,
            editorVersionTask: resolved.Task);
        await ghcp.StartAsync(ct);

        try
        {
            HttpClient client = ghcp.GetTestClient();
            byte[] chatRequest = await File.ReadAllBytesAsync(
                Path.Combine(HostFixture.ScenariosDirectory(), "s1", "request.json"),
                ct);
            using HttpResponseMessage chat = await HostFixture.PostChatAsync(client, "/chat/completions", chatRequest);
            await Assert.That((int)chat.StatusCode).IsEqualTo(200);

            List<EditorVersionCapturedRequest> requests = ReadCapture(captureDirectory);
            EditorVersionCapturedRequest exchange = requests.Single(entry => entry.Path == MockEndpointMap.TokenPath);
            await Assert.That(exchange.EditorVersion).IsEqualTo("vscode/1.104.3");
            EditorVersionCapturedRequest[] chats = requests.Where(entry => entry.Path == MockEndpointMap.ChatPath).ToArray();
            await Assert.That(chats.Length).IsGreaterThan(0);
            foreach (EditorVersionCapturedRequest request in chats)
            {
                await Assert.That(request.EditorVersion).IsEqualTo("vscode/2.3.4");
            }
        }
        finally
        {
            await ghcp.StopAsync(CancellationToken.None);
            await ghcp.DisposeAsync();
            await HostFixture.StopAsync(mock);
            Directory.Delete(captureDirectory, recursive: true);
        }
    }

    [Test, Timeout(15_000)]
    public async Task AuthCarriesNoEditorVersion(CancellationToken ct)
    {
        string home = NewTempDirectory();
        var seen = new List<(string Path, string? EditorVersion)>();

        try
        {
            var environment = new TestHostEnvironment(
                home,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["GHCP_HOME"] = home });

            var handler = new DelegateHttpHandler((request, _) =>
            {
                string path = request.RequestUri!.AbsolutePath;
                lock (seen)
                {
                    seen.Add((
                        path,
                        request.Headers.TryGetValues("editor-version", out IEnumerable<string>? values)
                            ? values.FirstOrDefault()
                            : null));
                }

                HttpResponseMessage response = path switch
                {
                    "/login/device/code" => Json(
                        """{"device_code":"dev","user_code":"CODE","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}"""),
                    "/login/oauth/access_token" => Json("""{"access_token":"ghu_FAKE_auth_0001"}"""),
                    "/user" => Json("""{"login":"mock-user"}"""),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound),
                };
                return Task.FromResult(response);
            });

            using var output = new StringWriter();
            using var error = new StringWriter();
            int exit = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, "https://github.test/", "https://github.api.test/"),
                environment,
                TimeProvider.System,
                output,
                error,
                primaryHandlerFactory: () => handler,
                cancellationToken: ct);

            await Assert.That(exit).IsEqualTo(0);
            await Assert.That(seen.Count).IsGreaterThan(0);
            await Assert.That(seen.All(entry => entry.EditorVersion is null)).IsTrue();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(15_000)]
    public async Task TheMockEditorVersionBodyIsUsedWhateverTheHttpStatus(CancellationToken ct)
    {
        (WebApplication mock, TestServer server, _) = await HostFixture.StartMockAsync();
        string home = NewTempDirectory();

        try
        {
            using HttpClient mockClient = server.CreateClient();
            using var content = new StringContent(
                """{"editorVersionStatus":404}""",
                Encoding.UTF8,
                "application/json");
            using HttpResponseMessage control = await mockClient.PostAsync(MockEndpointMap.ControlPath, content, ct);
            await Assert.That((int)control.StatusCode).IsEqualTo(204);

            var platformServices = new ServiceCollection();
            PlatformRegistration.AddGhcpPlatform(
                platformServices,
                new TestHostEnvironment(home, new Dictionary<string, string>(StringComparer.Ordinal)),
                TimeProvider.System);
            await using ServiceProvider platform = platformServices.BuildServiceProvider();

            var resolver = new EditorVersionResolver(
                HostFixture.EditorVersionUrl,
                localProbeEnabled: false,
                new HostCatalogFactory(new MockBaseGuard(server.CreateHandler())),
                platform.GetRequiredService<IEditorInstallProbe>(),
                platform.GetRequiredService<IExternalProcessLauncher>(),
                TimeProvider.System);

            await Assert.That(await resolver.ResolveAsync(ct)).IsEqualTo(MockEndpointMap.EditorVersion);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
            await HostFixture.StopAsync(mock);
        }
    }

    [Test, Timeout(15_000)]
    public async Task TheFixtureEditorUrlHitsTheGuardAndNeverTheNetwork(CancellationToken ct)
    {
        (WebApplication mock, TestServer server, _) = await HostFixture.StartMockAsync();
        string home = NewTempDirectory();

        try
        {
            var environment = new TestHostEnvironment(
                home,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["GHCP_HOME"] = home,
                    ["GHCP_EDITOR_VERSION_URL"] = HostFixture.EditorVersionUrl,
                });

            var platformServices = new ServiceCollection();
            PlatformRegistration.AddGhcpPlatform(platformServices, environment, TimeProvider.System);
            await using ServiceProvider platform = platformServices.BuildServiceProvider();

            string appDirectory = platform.GetRequiredService<IAppDataLocation>().GetAppDirectory();
            var warnings = new List<string>();
            GhcpOptions options = await GhcpOptionsResolver.ResolveAsync(
                new GhcpOptionInputs(),
                environment,
                platform.GetRequiredService<IOwnerOnlyFileStore>(),
                Path.Combine(appDirectory, "config.json"),
                warnings.Add,
                ct);

            await Assert.That(options.EditorVersionUrl.Value).IsEqualTo(HostFixture.EditorVersionUrl);
            await Assert.That(options.EditorVersionUrl.Source).IsEqualTo(GhcpOptionSource.Environment);

            var resolver = new EditorVersionResolver(
                options.EditorVersionUrl.Value,
                localProbeEnabled: false,
                new HostCatalogFactory(new MockBaseGuard(server.CreateHandler())),
                platform.GetRequiredService<IEditorInstallProbe>(),
                platform.GetRequiredService<IExternalProcessLauncher>(),
                TimeProvider.System);

            await Assert.That(await resolver.ResolveAsync(ct)).IsEqualTo(MockEndpointMap.EditorVersion);
            await Assert.That(mock.Services.GetRequiredService<MockControlState>().GetPathCount(
                MockEndpointMap.EditorVersionPath)).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
            await HostFixture.StopAsync(mock);
        }
    }

    [Test, Timeout(15_000)]
    public async Task AStartWithoutAnExplicitEditorUrlResolvesThroughTheGuardAndNeverASocket(CancellationToken ct)
    {
        string home = NewTempDirectory();
        var editorHandler = new RecordingHandler(
            () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("pkgver=" + MockEndpointMap.EditorVersion),
            });

        try
        {
            // No GHCP_EDITOR_VERSION_URL in the dictionary: the fixture default must be the mock host,
            // not the product's AUR default, and the bootstrap editor client must go through the guard.
            var environment = new TestHostEnvironment(
                home,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["GHCP_HOME"] = home });
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exit = await StartCommand.RunAsync(
                new StartCommandOptions("127.0.0.1", "4141", GitHubToken: null, GitHubApiBaseUrl: null),
                environment,
                TimeProvider.System,
                output,
                error,
                ct,
                bootstrapPrimaryHandlerFactory: () => new MockBaseGuard(editorHandler));

            // The next bootstrap step is the origin: non-interactive with no token exits 2.
            await Assert.That(exit).IsEqualTo(2);
            await Assert.That(error.ToString()).Contains("--github-token");

            List<Uri> requests = editorHandler.Requests;
            await Assert.That(requests.Count).IsEqualTo(1);
            await Assert.That(requests[0].Host).IsEqualTo(HostFixture.EditorApiHost);
            await Assert.That(requests[0].AbsolutePath).IsEqualTo(MockEndpointMap.EditorVersionPath);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string NewTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "ghcp-editor-header-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed record EditorVersionCapturedRequest(string Path, string? EditorVersion);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _response;
        private readonly List<Uri> _requests = [];

        public RecordingHandler(Func<HttpResponseMessage> response) => _response = response;

        public List<Uri> Requests
        {
            get
            {
                lock (_requests)
                {
                    return [.. _requests];
                }
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            lock (_requests)
            {
                _requests.Add(request.RequestUri!);
            }

            return Task.FromResult(_response());
        }
    }

    private static List<EditorVersionCapturedRequest> ReadCapture(string captureDirectory)
    {
        var requests = new List<EditorVersionCapturedRequest>();

        foreach (string file in Directory.GetFiles(captureDirectory, "*.jsonl"))
        {
            foreach (string line in File.ReadAllLines(file))
            {
                using JsonDocument document = JsonDocument.Parse(line);
                JsonElement root = document.RootElement;
                requests.Add(new EditorVersionCapturedRequest(
                    root.GetProperty(MockCaptureWriter.PathKey).GetString()!,
                    root.GetProperty(MockCaptureWriter.EditorVersionKey).GetString()));
            }
        }

        return requests;
    }
}
