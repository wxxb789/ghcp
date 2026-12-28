using System.Net;
using System.Net.Sockets;
using System.Text;
using Ghcp.Features.AuthCommand;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Hosting;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

public sealed class ConfigCommandTests
{
    [Test, Timeout(10_000)]
    public async Task StartAndAuthAcceptConfiguredGheDomain(CancellationToken ct)
    {
        (int startExit, _, string startError) = await RunAsync(
            """{"gheDomain":"x.ghe.com"}""",
            ["start"], ct);
        (int authExit, _, string authError) = await RunAsync(
            """{"gheDomain":"x.ghe.com"}""",
            ["auth", "--account", "work"], ct);

        await Assert.That(startExit).IsEqualTo(2);
        await Assert.That(startError).Contains("no GitHub token");
        await Assert.That(startError.Contains("Goal 0013", StringComparison.Ordinal)).IsFalse();
        await Assert.That(authExit).IsEqualTo(1);
        await Assert.That(authError).Contains("Failed to get device code");
        await Assert.That(authError.Contains("Goal 0013", StringComparison.Ordinal)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AnEmptyGheDomainIsAccepted(CancellationToken ct)
    {
        (int startExit, _, string startError) = await RunAsync(
            """{"gheDomain":""}""",
            ["start"], ct);

        await Assert.That(startExit).IsEqualTo(2);
        await Assert.That(startError).Contains("no GitHub token");
        await Assert.That(startError.Contains("Goal 0013", StringComparison.Ordinal)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StartRunsRoutedModeAndFailsCompileWithoutCredentials(CancellationToken ct)
    {
        (int exitCode, _, string error) = await RunAsync(
            """{"accountRouting":{"baseHostname":"base.localhost","defaultAccount":"default"}}""",
            ["start"], ct);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(error).Contains("accountRouting selects missing default account \"default\".");
    }

    [Test, Timeout(10_000)]
    public async Task AuthIgnoresValidAccountRouting(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-configcmd");
        var requestedPaths = new List<string>();
        try
        {
            File.WriteAllText(
                Path.Combine(home, "config.json"),
                """{"accountRouting":{"baseHostname":"base.localhost","defaultAccount":"default"}}""");

            var environment = new TestHostEnvironment(
                home,
                new() { ["GHCP_HOME"] = home, ["GHCP_EDITOR_VERSION_URL"] = "off" });
            using var output = new StringWriter();
            using var error = new StringWriter();

            await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, "https://github.test/", "https://github.api.test/"),
                environment,
                TimeProvider.System,
                output,
                error,
                primaryHandlerFactory: () => new DelegateHttpHandler((request, _) =>
                {
                    string path = request.RequestUri!.AbsolutePath;
                    lock (requestedPaths)
                    {
                        requestedPaths.Add(path);
                    }

                    return Task.FromResult(path switch
                    {
                        "/login/device/code" => Json(
                            """{"device_code":"dev","user_code":"CODE","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}"""),
                        "/login/oauth/access_token" => Json("""{"access_token":"ghu_FAKE_auth_0001"}"""),
                        _ => new HttpResponseMessage(HttpStatusCode.NotFound),
                    });
                }),
                cancellationToken: ct);

            await Assert.That(requestedPaths.Contains("/login/device/code")).IsTrue();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(10_000)]
    public async Task InvalidM365FailsEveryCommandNamingTheKey(CancellationToken ct)
    {
        const string config = """{"m365":{"endpoint":"http://evil.test/api"}}""";

        (int startExit, _, string startError) = await RunAsync(config, ["start"], ct);
        (int authExit, _, string authError) = await RunAsync(config, ["auth"], ct);

        await Assert.That(startExit).IsEqualTo(1);
        await Assert.That(startError).Contains("config.json m365 is invalid");
        await Assert.That(authExit).IsEqualTo(1);
        await Assert.That(authError).Contains("config.json m365 is invalid");
    }

    [Test, Timeout(10_000)]
    public async Task AuthRefusesInvalidAccountRoutingAndFileBaseUrls(CancellationToken ct)
    {
        (int routingExit, _, string routingError) = await RunAsync(
            """{"accountRouting":{"baseHostname":"bad host!","defaultAccount":"x"}}""",
            ["auth", "--account", "work"], ct);
        (int baseExit, _, string baseError) = await RunAsync(
            """{"githubBaseUrl":"ftp://h"}""",
            ["auth", "--account", "work"], ct);

        await Assert.That(routingExit).IsEqualTo(1);
        await Assert.That(routingError).Contains("config.json accountRouting is invalid");
        await Assert.That(baseExit).IsEqualTo(1);
        await Assert.That(baseError).Contains("config.json githubBaseUrl");
    }

    [Test, Timeout(10_000)]
    public async Task InvalidFileBaseUrlFailsNamingTheKeyAndNeverTheValue(CancellationToken ct)
    {
        (int exitCode, _, string error) = await RunAsync(
            """{"githubApiBaseUrl":"https://u:p@example.test/"}""",
            ["start"], ct);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(error).Contains("config.json githubApiBaseUrl");
        await Assert.That(error.Contains("u:p", StringComparison.Ordinal)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task PendingKeysPrintOneWarningNamingAllOfThem(CancellationToken ct)
    {
        (int exitCode, _, string error) = await RunAsync(
            """{"responsesOfficialEmulator":true,"upstreamQueueConcurrency":1,"m365":{"endpoint":"https://delve.office.com/api"}}""",
            ["start"], ct);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(error).Contains("no GitHub token");
        await Assert.That(error.Contains("keys not applied yet", StringComparison.Ordinal)).IsFalse();
        await Assert.That(error.Contains("responsesOfficialEmulator (0015)", StringComparison.Ordinal)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task VerboseDumpHasOneLinePerOptionAndNeverPrintsTheToken(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(
            acceptedGitHubToken: "ghu_FAKE_VERBOSE_SECRET_0001");
        await using var occupied = new OccupiedPort();
        (int exitCode, _, string error) = await RunAsync(
            config: null,
            [
                "start",
                "--verbose",
                "--github-token",
                "ghu_FAKE_VERBOSE_SECRET_0001",
                "--port",
                occupied.Port.ToString(),
                "--github-api-base-url",
                mock.Url,
                "--github-base-url",
                mock.Url,
            ], ct);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(error).Contains("port=" + occupied.Port + " (command line)");
        await Assert.That(error).Contains("host=127.0.0.1 (default)");
        await Assert.That(error).Contains("githubToken=<set> (command line)");
        await Assert.That(error).Contains("modelFallback.claudeOpus=claude-opus-5.5 (default)");
        await Assert.That(error.Contains("ghu_FAKE_VERBOSE_SECRET_0001", StringComparison.Ordinal)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task WithoutVerboseThereIsNoDump(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(
            acceptedGitHubToken: "ghu_FAKE_VERBOSE_SECRET_0002");
        await using var occupied = new OccupiedPort();
        (_, _, string error) = await RunAsync(
            config: null,
            [
                "start",
                "--github-token",
                "ghu_FAKE_VERBOSE_SECRET_0002",
                "--port",
                occupied.Port.ToString(),
                "--github-api-base-url",
                mock.Url,
                "--github-base-url",
                mock.Url,
            ], ct);

        await Assert.That(error.Contains("ghcp: debug:", StringComparison.Ordinal)).IsFalse();
        await Assert.That(error.Contains("ghu_FAKE_VERBOSE_SECRET_0002", StringComparison.Ordinal)).IsFalse();
    }

    [Test, Timeout(10_000)]
    [Arguments("https://editor.test/x", "https://editor.test/x")]
    [Arguments("https://h:8443/p", "https://h:8443/p")]
    [Arguments("https://editor.test/x?token=SECRETPW", "https://editor.test/x?<redacted>")]
    public async Task VerboseDumpMasksEditorVersionUrlOnBothStreams(string value, string expected, CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(
            acceptedGitHubToken: "ghu_FAKE_VERBOSE_SECRET_0003");
        await using var occupied = new OccupiedPort();
        (int exitCode, string output, string error) = await RunAsync(
            null,
            new Dictionary<string, string>
            {
                [GhcpEnvironment.EditorVersionUrl] = value,
            },
            [
                "start",
                "--verbose",
                "--github-token",
                "ghu_FAKE_VERBOSE_SECRET_0003",
                "--port",
                occupied.Port.ToString(),
                "--github-api-base-url",
                mock.Url,
                "--github-base-url",
                mock.Url,
            ], ct);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(error).Contains($"editorVersionUrl={expected} (environment)");
        await Assert.That(error.Contains("SECRETPW", StringComparison.Ordinal)).IsFalse();
        await Assert.That(output.Contains("SECRETPW", StringComparison.Ordinal)).IsFalse();
    }

    [Test, Timeout(10_000)]
    [Arguments("https://u:SECRETPW@editor.test/x")]
    [Arguments("https://u:SECRETPW@[bad/a@b")]
    [Arguments("https://u:SECRETPW@[bad?q=a@b")]
    [Arguments("@SECRETPW")]
    [Arguments(@"C:\u:SECRETPW@x")]
    [Arguments(@"\\host\u:SECRETPW@x")]
    [Arguments("/u:SECRETPW@host/x")]
    [Arguments("foo:u:SECRETPW@x")]
    [Arguments("news:u:SECRETPW@x")]
    [Arguments("urn:u:SECRETPW")]
    [Arguments("user:SECRETPW@proxy.example.com:8080")]
    [Arguments("https://u:x@h/x?token=SECRETPW")]
    [Arguments("https://h/x#SECRETPW")]
    public async Task InvalidEnvironmentEditorVersionUrlExitsTwoWithoutEchoingTheValue(string value, CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(
            acceptedGitHubToken: "ghu_FAKE_VERBOSE_SECRET_0003");
        await using var occupied = new OccupiedPort();
        (int exitCode, string output, string error) = await RunAsync(
            null,
            new Dictionary<string, string>
            {
                [GhcpEnvironment.EditorVersionUrl] = value,
            },
            [
                "start",
                "--verbose",
                "--github-token",
                "ghu_FAKE_VERBOSE_SECRET_0003",
                "--port",
                occupied.Port.ToString(),
                "--github-api-base-url",
                mock.Url,
                "--github-base-url",
                mock.Url,
            ], ct);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(error).Contains(GhcpEnvironment.EditorVersionUrl + ":");
        await Assert.That(error.Contains("SECRETPW", StringComparison.Ordinal)).IsFalse();
        await Assert.That(output.Contains("SECRETPW", StringComparison.Ordinal)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task VerboseDumpTagsTheStoreTokenSource(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        await using var occupied = new OccupiedPort();
        string home = HostFixture.NewTempDirectory("ghcp-configcmd");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(home, MockCredentials.GitHubToken);
            var environment = new TestHostEnvironment(
                home,
                new() { ["GHCP_HOME"] = home, ["GHCP_EDITOR_VERSION_URL"] = "off" });
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exitCode = await GhcpCli.InvokeAsync(
                [
                    "start",
                    "--verbose",
                    "--port",
                    occupied.Port.ToString(),
                    "--github-api-base-url",
                    mock.Url,
                    "--github-base-url",
                    mock.Url,
                ],
                output,
                error,
                environment,
                OutboundGuard.Configure).WaitAsync(ct);

            await Assert.That(exitCode).IsEqualTo(1);
            await Assert.That(error.ToString()).Contains("githubToken=<set> (store)");
            await Assert.That(error.ToString().Contains(MockCredentials.GitHubToken, StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(10_000)]
    public async Task LegacyConfigTokenIsNotATokenOrigin(CancellationToken ct)
    {
        (int exitCode, _, string error) = await RunAsync(
            """{"githubToken":"gho_FAKE_LEGACY_0001"}""",
            ["start"], ct);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(error).Contains("githubToken");
        await Assert.That(error.Contains("gho_FAKE_LEGACY_0001", StringComparison.Ordinal)).IsFalse();
    }

    private static Task<(int ExitCode, string Output, string Error)> RunAsync(
        string? config,
        string[] args,
        CancellationToken ct) => RunAsync(config, variables: null, args, ct);

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(
        string? config,
        Dictionary<string, string>? variables,
        string[] args,
        CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-configcmd");
        try
        {
            if (config is not null)
            {
                File.WriteAllText(Path.Combine(home, "config.json"), config);
            }

            var values = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["GHCP_HOME"] = home,
                ["GHCP_EDITOR_VERSION_URL"] = "off",
            };
            if (variables is not null)
            {
                foreach ((string name, string value) in variables)
                {
                    values[name] = value;
                }
            }

            var environment = new TestHostEnvironment(home, values);
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exitCode = await GhcpCli.InvokeAsync(args, output, error, environment, OutboundGuard.Configure).WaitAsync(ct);
            return (exitCode, output.ToString(), error.ToString());
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

    private sealed class OccupiedPort : IAsyncDisposable
    {
        private readonly TcpListener _listener;

        public OccupiedPort()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        }

        public int Port { get; }

        public ValueTask DisposeAsync()
        {
            _listener.Stop();
            return ValueTask.CompletedTask;
        }
    }
}
