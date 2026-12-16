using System.Net;
using System.Text;
using Ghcp.Features.AuthCommand;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubDeviceFlow;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Features.StartCommand;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class TokenOriginTests
{
    private static readonly Uri GitHubBase = new("https://github.test/");
    private static readonly Uri GitHubApiBase = new("https://github.api.test/");

    [Test, Timeout(10_000)]
    public async Task PrecedenceTableFlagOverEnvOverStoreAndGhTokenIgnored(CancellationToken ct)
    {
        string tempDir = NewTempDirectory();
        await using LoopbackStub stub = await LoopbackStub.StartAsync();
        Uri githubBase = stub.BaseUri;
        Uri githubApiBase = stub.BaseUri;
        try
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
            var env = new TestHostEnvironment(tempDir, new()
            {
                ["GHCP_HOME"] = tempDir,
                [GhcpEnvironment.GitHubToken] = "ghu_FAKE_env_0001",
                ["GH_TOKEN"] = "gho_FAKE_gh_cli_0001",
            });

            var seenUserAuthHeaders = new List<string>();
            var handler = new DelegateHttpHandler((req, _) =>
            {
                if (req.RequestUri!.AbsolutePath == "/login/device/code")
                {
                    return Task.FromResult(JsonResponse(
                        """{"device_code":"dev-1","user_code":"CODE","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}"""));
                }

                if (req.RequestUri.AbsolutePath == "/login/oauth/access_token")
                {
                    return Task.FromResult(JsonResponse("""{"access_token":"ghu_FAKE_device_0099"}"""));
                }

                if (req.RequestUri.AbsolutePath == "/user")
                {
                    seenUserAuthHeaders.Add(req.Headers.Authorization?.ToString() ?? string.Empty);
                    return Task.FromResult(JsonResponse("""{"login":"octocat"}"""));
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            await using ServiceProvider sp = BuildServices(env, clock, handler);
            IAppDataLocation location = sp.GetRequiredService<IAppDataLocation>();
            GitHubTokenStore store = sp.GetRequiredService<GitHubTokenStore>();
            GitHubDeviceFlowClient deviceFlow = sp.GetRequiredService<GitHubDeviceFlowClient>();

            // Flag wins over env & store, and never writes to store.
            using var out1 = new StringWriter();
            using var err1 = new StringWriter();
            GitHubTokenOrigin flagToken = await StartCommand.ResolveOriginAsync(
                new StartCommandOptions("127.0.0.1", "4141", "ghu_FAKE_flag_0001", null),
                env, githubBase, githubApiBase, location, store, deviceFlow, out1, err1, CancellationToken.None);
            await Assert.That(flagToken.Token).IsEqualTo("ghu_FAKE_flag_0001");
            await Assert.That(File.Exists(GitHubTokenStore.CredentialsPath(tempDir))).IsFalse();

            // Env wins over store, and never writes to store.
            GitHubTokenOrigin envToken = await StartCommand.ResolveOriginAsync(
                new StartCommandOptions("127.0.0.1", "4141", null, null),
                env, githubBase, githubApiBase, location, store, deviceFlow, out1, err1, CancellationToken.None);
            await Assert.That(envToken.Token).IsEqualTo("ghu_FAKE_env_0001");
            await Assert.That(File.Exists(GitHubTokenStore.CredentialsPath(tempDir))).IsFalse();

            // Non-interactive start with GH_TOKEN alone ignores GH_TOKEN -> exits 2 (StartOriginUsageException) without sending GH_TOKEN.
            var ghOnlyEnv = new TestHostEnvironment(tempDir, new()
            {
                ["GHCP_HOME"] = tempDir,
                ["GH_TOKEN"] = "gho_FAKE_gh_cli_0001",
                [GhcpEnvironment.GitHubApiBaseUrl] = stub.BaseUri.AbsoluteUri,
                [GhcpEnvironment.GitHubBaseUrl] = stub.BaseUri.AbsoluteUri,
            }, isInteractiveTerminal: false);
            StartOriginUsageException? usageError = null;
            try
            {
                await StartCommand.ResolveOriginAsync(
                    new StartCommandOptions("127.0.0.1", "4141", null, null),
                    ghOnlyEnv, githubBase, githubApiBase, location, store, deviceFlow, out1, err1, CancellationToken.None);
            }
            catch (StartOriginUsageException ex)
            {
                usageError = ex;
            }

            await Assert.That(usageError).IsNotNull();
            string usageMessage = usageError!.Message;
            await Assert.That(usageMessage.Contains("--github-token", StringComparison.Ordinal)).IsTrue();
            await Assert.That(usageMessage.Contains("GHCP_GITHUB_TOKEN", StringComparison.Ordinal)).IsTrue();
            await Assert.That(usageMessage.Contains("ghcp auth", StringComparison.Ordinal)).IsTrue();
            await Assert.That(seenUserAuthHeaders.Any(h => h.Contains("gho_FAKE_gh_cli_0001", StringComparison.Ordinal))).IsFalse();

            using var exitOut = new StringWriter();
            using var exitErr = new StringWriter();
            int exitCode = await StartCommand.RunAsync(
                new StartCommandOptions("127.0.0.1", "4141", null, null)
                {
                    ConfigureSocketsHandler = OutboundGuard.Configure,
                },
                ghOnlyEnv,
                clock,
                exitOut,
                exitErr,
                CancellationToken.None,
                bootstrapPrimaryHandlerFactory: () => handler);
            await Assert.That(exitCode).IsEqualTo(2);
            string exitMessage = exitErr.ToString();
            await Assert.That(exitMessage.Contains("--github-token", StringComparison.Ordinal)).IsTrue();
            await Assert.That(exitMessage.Contains("GHCP_GITHUB_TOKEN", StringComparison.Ordinal)).IsTrue();
            await Assert.That(exitMessage.Contains("ghcp auth", StringComparison.Ordinal)).IsTrue();

            var ghOnlyInteractiveEnv = new TestHostEnvironment(tempDir, new()
            {
                ["GHCP_HOME"] = tempDir,
                ["GH_TOKEN"] = "gho_FAKE_gh_cli_0001",
            }, isInteractiveTerminal: true);
            GitHubTokenOrigin interactiveToken = await StartCommand.ResolveOriginAsync(
                new StartCommandOptions("127.0.0.1", "4141", null, null),
                ghOnlyInteractiveEnv, githubBase, githubApiBase, location, store, deviceFlow, out1, err1, CancellationToken.None);
            await Assert.That(interactiveToken.Token).IsEqualTo("ghu_FAKE_device_0099");
            await Assert.That(seenUserAuthHeaders.Any(h => h.Contains("gho_FAKE_gh_cli_0001", StringComparison.Ordinal))).IsFalse();

            string credentialsPath = GitHubTokenStore.CredentialsPath(tempDir);
            await store.SaveAccountAsync(credentialsPath, null, "ghu_FAKE_store_0001", null, null, CancellationToken.None);
            byte[] seededStoreBytes = await File.ReadAllBytesAsync(credentialsPath, ct);

            GitHubTokenOrigin flagOverStore = await StartCommand.ResolveOriginAsync(
                new StartCommandOptions("127.0.0.1", "4141", "ghu_FAKE_flag_over_store_0002", null),
                env, githubBase, githubApiBase, location, store, deviceFlow, out1, err1, CancellationToken.None);
            await Assert.That(flagOverStore.Token).IsEqualTo("ghu_FAKE_flag_over_store_0002");
            await Assert.That((await File.ReadAllBytesAsync(credentialsPath, ct)).AsSpan().SequenceEqual(seededStoreBytes)).IsTrue();

            GitHubTokenOrigin envOverStore = await StartCommand.ResolveOriginAsync(
                new StartCommandOptions("127.0.0.1", "4141", null, null),
                env, githubBase, githubApiBase, location, store, deviceFlow, out1, err1, CancellationToken.None);
            await Assert.That(envOverStore.Token).IsEqualTo("ghu_FAKE_env_0001");
            await Assert.That((await File.ReadAllBytesAsync(credentialsPath, ct)).AsSpan().SequenceEqual(seededStoreBytes)).IsTrue();

            GitHubTokenOrigin storeToken = await StartCommand.ResolveOriginAsync(
                new StartCommandOptions("127.0.0.1", "4141", null, null),
                ghOnlyEnv, githubBase, githubApiBase, location, store, deviceFlow, out1, err1, CancellationToken.None);
            await Assert.That(storeToken.Token).IsEqualTo("ghu_FAKE_store_0001");
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    [Test, Timeout(10_000)]
    public async Task NoCredentialOrUser401RunsDeviceFlowAndPersists(CancellationToken ct)
    {
        string tempDir = NewTempDirectory();
        try
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
            var env = new TestHostEnvironment(tempDir, new() { ["GHCP_HOME"] = tempDir }, isInteractiveTerminal: true);
            int deviceCodeRequests = 0;

            var handler = new DelegateHttpHandler((req, _) =>
            {
                if (req.RequestUri!.AbsolutePath == "/login/device/code")
                {
                    deviceCodeRequests++;
                    return Task.FromResult(JsonResponse(
                        """{"device_code":"dev-1","user_code":"CODE","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}"""));
                }

                if (req.RequestUri.AbsolutePath == "/login/oauth/access_token")
                {
                    string newToken = deviceCodeRequests == 1 ? "ghu_FAKE_first_0001" : "ghu_FAKE_reauth_0002";
                    return Task.FromResult(JsonResponse($"{{\"access_token\":\"{newToken}\"}}"));
                }

                if (req.RequestUri.AbsolutePath == "/user")
                {
                    string auth = req.Headers.Authorization?.ToString() ?? string.Empty;
                    if (auth == "token ghu_FAKE_stale_0000")
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                    }

                    return Task.FromResult(JsonResponse("""{"login":"octocat"}"""));
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            await using ServiceProvider sp = BuildServices(env, clock, handler);
            IAppDataLocation location = sp.GetRequiredService<IAppDataLocation>();
            GitHubTokenStore store = sp.GetRequiredService<GitHubTokenStore>();
            GitHubDeviceFlowClient deviceFlow = sp.GetRequiredService<GitHubDeviceFlowClient>();
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();

            GitHubTokenOrigin first = await StartCommand.ResolveOriginAsync(
                new StartCommandOptions("127.0.0.1", "4141", null, null),
                env, GitHubBase, GitHubApiBase, location, store, deviceFlow, outWriter, errWriter, CancellationToken.None);
            await Assert.That(first.Token).IsEqualTo("ghu_FAKE_first_0001");
            GitHubStoredCredential? persisted1 = await store.ReadActiveAsync(GitHubTokenStore.CredentialsPath(tempDir), null, CancellationToken.None);
            await Assert.That(persisted1!.GitHubToken).IsEqualTo("ghu_FAKE_first_0001");

            await store.SaveAccountAsync(GitHubTokenStore.CredentialsPath(tempDir), null, "ghu_FAKE_stale_0000", null, null, CancellationToken.None);
            GitHubTokenOrigin reauth = await StartCommand.ResolveOriginAsync(
                new StartCommandOptions("127.0.0.1", "4141", null, null),
                env, GitHubBase, GitHubApiBase, location, store, deviceFlow, outWriter, errWriter, CancellationToken.None);
            await Assert.That(reauth.Token).IsEqualTo("ghu_FAKE_reauth_0002");
            GitHubStoredCredential? persisted2 = await store.ReadActiveAsync(GitHubTokenStore.CredentialsPath(tempDir), null, CancellationToken.None);
            await Assert.That(persisted2!.GitHubToken).IsEqualTo("ghu_FAKE_reauth_0002");
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ActiveAccountWithGheDomainIsRefused(CancellationToken ct)
    {
        string tempDir = NewTempDirectory();
        try
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
            var env = new TestHostEnvironment(tempDir, new() { ["GHCP_HOME"] = tempDir });
            var handler = new DelegateHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
            await using ServiceProvider sp = BuildServices(env, clock, handler);

            IAppDataLocation location = sp.GetRequiredService<IAppDataLocation>();
            GitHubTokenStore store = sp.GetRequiredService<GitHubTokenStore>();
            GitHubDeviceFlowClient deviceFlow = sp.GetRequiredService<GitHubDeviceFlowClient>();
            await store.SaveAccountAsync(GitHubTokenStore.CredentialsPath(tempDir), null, "ghu_FAKE_ghe_0001", "corp.ghe.com", null, CancellationToken.None);

            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            InvalidOperationException? caught = null;
            try
            {
                await StartCommand.ResolveOriginAsync(
                    new StartCommandOptions("127.0.0.1", "4141", null, null),
                    env, GitHubBase, GitHubApiBase, location, store, deviceFlow, outWriter, errWriter, CancellationToken.None);
            }
            catch (InvalidOperationException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught!.Message.Contains("GHE accounts need Goal 0013", StringComparison.Ordinal)).IsTrue();
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    [Test, Timeout(10_000)]
    [Arguments("m365")]
    [Arguments("-bad")]
    [Arguments("bad name")]
    public async Task AuthCommandRejectsBadOrReservedAccountNamesWithExitTwoAndNoWrite(string badAccount, CancellationToken ct)
    {
        string tempDir = NewTempDirectory();
        try
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
            var env = new TestHostEnvironment(tempDir, new() { ["GHCP_HOME"] = tempDir });
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();

            int exit = await AuthCommand.RunAsync(
                new AuthCommandOptions(badAccount, false, false, GitHubBase.AbsoluteUri, GitHubApiBase.AbsoluteUri),
                env, clock, outWriter, errWriter, cancellationToken: ct);

            await Assert.That(exit).IsEqualTo(2);
            await Assert.That(File.Exists(GitHubTokenStore.CredentialsPath(tempDir))).IsFalse();
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    [Test, Timeout(10_000)]
    public async Task AStoredTokenStartSendsItsIdentityCheckThroughTheBootstrapHandler(CancellationToken ct)
    {
        string tempDir = NewTempDirectory();
        var seen = new List<(string Host, string Path, string? Authorization)>();
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(tempDir, "ghu_FAKE_bootstrap_0001");
            var environment = new TestHostEnvironment(
                tempDir,
                new() { ["GHCP_HOME"] = tempDir, ["GHCP_EDITOR_VERSION_URL"] = "off" });
            var handler = new DelegateHttpHandler((request, _) =>
            {
                lock (seen)
                {
                    seen.Add((
                        request.RequestUri!.Host,
                        request.RequestUri.AbsolutePath,
                        request.Headers.Authorization?.ToString()));
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            });

            using var output = new StringWriter();
            using var error = new StringWriter();
            int exit = await StartCommand.RunAsync(
                new StartCommandOptions("127.0.0.1", "4141", null, "https://github.api.test/")
                {
                    ConfigureSocketsHandler = OutboundGuard.Configure,
                },
                environment,
                TimeProvider.System,
                output,
                error,
                ct,
                bootstrapPrimaryHandlerFactory: () => new MockBaseGuard(handler));

            // A rejected stored token takes the non-interactive exit-2 path, but only after the identity
            // call: a bootstrap GitHub client that ignores the injected handler would never reach it.
            await Assert.That(exit).IsEqualTo(2);
            await Assert.That(error.ToString()).Contains("stored GitHub token was rejected");

            List<(string Host, string Path, string? Authorization)> requests;
            lock (seen)
            {
                requests = [.. seen];
            }

            await Assert.That(requests.Count).IsEqualTo(1);
            await Assert.That(requests[0].Host).IsEqualTo(HostFixture.GitHubApiHost);
            await Assert.That(requests[0].Path).IsEqualTo("/user");
            await Assert.That(requests[0].Authorization ?? string.Empty).Contains("ghu_FAKE_bootstrap_0001");
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    private static ServiceProvider BuildServices(IPlatformEnvironment env, TimeProvider clock, HttpMessageHandler handler)
    {
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services, env, clock);
        CopilotHttpClientSetup.AddGitHubClient(services, () => handler);
        services.AddLogging();
        services.AddSingleton<GitHubTokenStore>();
        services.AddSingleton<GitHubDeviceFlowClient>();
        return services.BuildServiceProvider();
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string NewTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ghcp-origin-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class LoopbackStub : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private LoopbackStub(WebApplication app, Uri baseUri)
        {
            _app = app;
            BaseUri = baseUri;
        }

        public Uri BaseUri { get; }

        public static async Task<LoopbackStub> StartAsync()
        {
            WebApplication app = WebApplication.CreateSlimBuilder().Build();
            app.MapGet("/user", () => Results.StatusCode(StatusCodes.Status401Unauthorized));
            app.Urls.Add("http://127.0.0.1:0");
            await app.StartAsync();
            string address = app.Services
                .GetRequiredService<IServer>()
                .Features
                .Get<IServerAddressesFeature>()!
                .Addresses
                .Single();
            return new LoopbackStub(app, new Uri(address.TrimEnd('/') + "/"));
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
