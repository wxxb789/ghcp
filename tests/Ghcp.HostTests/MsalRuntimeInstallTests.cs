using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Hosting;
using Ghcp.HostTests.Platform;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TUnit.Core.Enums;
using MicrosoftLogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Ghcp.HostTests;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeInstallTests
{
    private static TrustStoreSnapshot? _snapshot;

    [Before(Class)]
    public static void SnapshotCertificates() => _snapshot = TrustStoreSnapshot.Capture();

    [After(Class)]
    public static void VerifyCertificates() => TrustStoreSnapshot.VerifyWindows(_snapshot);

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments("envA")]
    [Arguments("configA")]
    [Arguments("none")]
    [Arguments("envB")]
    public async Task NuGetClientUsesConfiguredTrustForTlsDownload(string source, CancellationToken ct)
    {
        await using var mock = new NuGetMockFixture();
        (MsalRuntimePins.Entry pin, string packageHash) = await StartSyntheticAsync(mock, tls: true, ct: ct);
        string home = WindowsTestDirectory.New();
        try
        {
            var variables = new Dictionary<string, string>(StringComparer.Ordinal);
            if (source is "envA" or "envB")
            {
                variables["GHCP_EXTRA_CA_CERTS"] = source == "envA" ? mock.RootAPath : mock.RootBPath;
            }
            else if (source == "configA")
            {
                string path = JsonEncodedText.Encode(mock.RootAPath).ToString();
                await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, $$"""{"extraCaCertsPath":"{{path}}"}""");
            }

            bool trusted = source is "envA" or "configA";
            InstallRun run = await RunInstallAsync(
                home, variables, mock, tls: true, pin, packageHash, trustNotice: true, ct: ct);

            await Assert.That(run.Exit).IsEqualTo(trusted ? 0 : 1);
            await Assert.That(run.Error.Contains("Microsoft Software License Terms", StringComparison.Ordinal)).IsTrue();
            if (trusted)
            {
                AssertInstalled(run.Output, home, pin);
                await Assert.That(File.Exists(FinalPath(home, pin))).IsTrue();
                await Assert.That(mock.Feed.Snapshot().Count).IsGreaterThanOrEqualTo(1);
            }
            else
            {
                AssertUnavailable(run.Output, "could not read package: tls");
                await AssertNoArtifacts(FinalPath(home, pin));
                await Assert.That(mock.Feed.Snapshot().Count).IsEqualTo(0);
            }
        }
        finally
        {
            WindowsTestDirectory.Delete(home);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task InstallCliPrintsNoticeBeforeFirstRequestAndSecondRunDownloadsNothing(CancellationToken ct)
    {
        await using var mock = new NuGetMockFixture();
        (MsalRuntimePins.Entry pin, string packageHash) = await StartSyntheticAsync(mock, tls: false, ct: ct);
        string home = WindowsTestDirectory.New();
        try
        {
            InstallRun first = await RunInstallAsync(
                home, new Dictionary<string, string>(StringComparer.Ordinal), mock, tls: false, pin,
                packageHash, trustNotice: true, ct: ct);

            await Assert.That(first.Exit).IsEqualTo(0);
            await Assert.That(first.Notices.Count).IsEqualTo(1);
            await Assert.That(first.Error.Contains(first.Notices[0].Text, StringComparison.Ordinal)).IsTrue();
            await Assert.That(first.Notices[0].Sequence).IsEqualTo(0);
            await Assert.That(first.Notices[0].Text).Contains($"{MsalRuntimePins.PackageId} {MsalRuntimePins.Version}");
            await Assert.That(first.Notices[0].Text).Contains("Microsoft Software License Terms");
            IReadOnlyList<MockNuGetRequest> requests = mock.Feed.Snapshot();
            await Assert.That(requests.Count).IsGreaterThanOrEqualTo(1);
            await Assert.That(requests[0].Sequence).IsEqualTo(1);
            AssertInstalled(first.Output, home, pin);
            string finalPath = FinalPath(home, pin);
            await Assert.That(File.Exists(finalPath)).IsTrue();
            await Assert.That(Directory.EnumerateFiles(Path.GetDirectoryName(finalPath)!)
                .Select(Path.GetFileName).SequenceEqual(["msalruntime.dll"])).IsTrue();
            await AssertNoTempFiles(Path.GetDirectoryName(finalPath)!);

            long requestsAfterFirst = mock.Feed.CurrentSequence;
            InstallRun second = await RunInstallAsync(
                home, new Dictionary<string, string>(StringComparer.Ordinal), mock, tls: false, pin,
                packageHash, trustNotice: false, ct: ct);
            await Assert.That(second.Exit).IsEqualTo(0);
            await Assert.That(second.Error.Contains("Microsoft Software License Terms", StringComparison.Ordinal)).IsFalse();
            await Assert.That(mock.Feed.CurrentSequence).IsEqualTo(requestsAfterFirst);
            AssertInstalled(second.Output, home, pin);
        }
        finally
        {
            WindowsTestDirectory.Delete(home);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task InstallCliFailureExitsOneWithUnavailableAndLeavesNoFile(CancellationToken ct)
    {
        await using var mock = new NuGetMockFixture();
        (MsalRuntimePins.Entry pin, string packageHash) = await StartSyntheticAsync(
            mock, tls: false, truncate: true, ct: ct);
        string home = WindowsTestDirectory.New();
        try
        {
            InstallRun run = await RunInstallAsync(
                home, new Dictionary<string, string>(StringComparer.Ordinal), mock, tls: false, pin,
                packageHash, trustNotice: true, ct: ct);

            await Assert.That(run.Exit).IsEqualTo(1);
            AssertUnavailable(run.Output, "could not read package: length-mismatch");
            await Assert.That(run.Notices.Count).IsEqualTo(1);
            await Assert.That(run.Notices[0].Sequence).IsEqualTo(0);
            await AssertNoArtifacts(FinalPath(home, pin));
        }
        finally
        {
            WindowsTestDirectory.Delete(home);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task InstallCliResetFailureExitsOneWithUnavailableAndLeavesNoFile(CancellationToken ct)
    {
        await using var mock = new NuGetMockFixture();
        (MsalRuntimePins.Entry pin, string packageHash) = await StartSyntheticAsync(
            mock, tls: false, reset: true, ct: ct);
        string home = WindowsTestDirectory.New();
        try
        {
            InstallRun run = await RunInstallAsync(
                home, new Dictionary<string, string>(StringComparer.Ordinal), mock, tls: false, pin,
                packageHash, trustNotice: true, ct: ct);

            await Assert.That(run.Exit).IsEqualTo(1);
            AssertUnavailable(run.Output, "could not read package: connection-reset");
            await Assert.That(run.Notices.Count).IsEqualTo(1);
            await Assert.That(run.Notices[0].Sequence).IsEqualTo(0);
            await AssertNoArtifacts(FinalPath(home, pin));
        }
        finally
        {
            WindowsTestDirectory.Delete(home);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task BackgroundInstallLogsTheNoticeOnceBeforeFirstRequest(CancellationToken ct)
    {
        await using var mock = new NuGetMockFixture();
        (byte[] package, MsalRuntimePins.Entry pin, string packageHash) = SyntheticMsalPackage.Create();
        string packagePath = Path.Combine(mock.Home, "synthetic.nupkg");
        await File.WriteAllBytesAsync(packagePath, package, ct);
        await mock.StartAsync(new MockUpstreamOptions
        {
            Port = 0,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
            NuGetPackagePath = packagePath,
        }, ct: ct);
        string home = WindowsTestDirectory.New();
        try
        {
            var services = new ServiceCollection();
            CopilotHttpClientSetup.AddUpstreamClients(services, null, null, OutboundGuard.Configure, null);
            using ServiceProvider httpProvider = services.BuildServiceProvider();
            MsalRuntimeHttpClient http = httpProvider.GetRequiredService<MsalRuntimeHttpClient>();
            var provisioner = new MsalRuntimeProvisioner(
                home,
                () => http(),
                TimeProvider.System,
                pin: pin,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: new Uri(mock.FeedUrl(false)),
                fallbackFeed: new Uri(mock.FeedUrl(true)),
                packageSha256: packageHash,
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) => new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version));
            using var broker = new MsalRuntimeM365TokenBroker(
                MsalRuntimeNative.Instance, provisioner, TimeProvider.System,
                TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120));
            var logger = new NoticeLogger(mock.Feed);
            var credential = new M365BrokerCredential(
                [broker], new M365BrokerOptions(["msal"]), TimeProvider.System, logger: logger);

            _ = await credential.TokenAsync(ct);
            (string text, long sequence) = await logger.Notice.Task.WaitAsync(ct);
            M365BrokerResult<M365BackendInstallState> installed = await credential.InstallAsync(null, ct);

            await Assert.That(sequence).IsEqualTo(0);
            await Assert.That(text).Contains($"{MsalRuntimePins.PackageId} {MsalRuntimePins.Version}");
            await Assert.That(text).Contains("Microsoft Software License Terms");
            await Assert.That(installed.Failure).IsNull();
            await Assert.That(installed.Value!.Kind).IsEqualTo(M365InstallKind.Installed);
            await Assert.That(mock.Feed.Snapshot()[0].Sequence).IsEqualTo(1);
            await Assert.That(logger.NoticeCount).IsEqualTo(1);
            await Assert.That(File.Exists(FinalPath(home, pin))).IsTrue();
        }
        finally
        {
            WindowsTestDirectory.Delete(home);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task InstallCliUsageAndConfigurationErrorsExitExpectedCodes(CancellationToken ct)
    {
        string home = WindowsTestDirectory.New();
        try
        {
            using (var output = new StringWriter(CultureInfo.InvariantCulture))
            using (var error = new StringWriter(CultureInfo.InvariantCulture))
            {
                var environment = new TestHostEnvironment(home, new() { ["GHCP_HOME"] = home });
                int exit = await GhcpCli.InvokeAsync(
                    ["m365", "install", "--bogus"], output, error, environment, OutboundGuard.Configure);
                await Assert.That(exit).IsEqualTo(2);
                await Assert.That(output.ToString()).IsEqualTo("");
                await Assert.That(error.ToString()).IsNotEmpty();
            }

            using (var output = new StringWriter(CultureInfo.InvariantCulture))
            using (var error = new StringWriter(CultureInfo.InvariantCulture))
            {
                var environment = new TestHostEnvironment(home, new()
                {
                    ["GHCP_HOME"] = home,
                    ["GHCP_EXTRA_CA_CERTS"] = "relative-ca.pem",
                });
                int exit = await GhcpCli.InvokeAsync(
                    ["m365", "install", "--json"], output, error, environment, OutboundGuard.Configure);
                await Assert.That(exit).IsEqualTo(1);
                await Assert.That(error.ToString()).Contains("GHCP_EXTRA_CA_CERTS");
                await Assert.That(output.ToString()).IsEqualTo("");
            }

            using (var output = new StringWriter(CultureInfo.InvariantCulture))
            using (var error = new StringWriter(CultureInfo.InvariantCulture))
            {
                var environment = new TestHostEnvironment(home, new()
                {
                    ["GHCP_HOME"] = home,
                    ["GHCP_USE_ENV_PROXY"] = "1",
                    ["HTTPS_PROXY"] = "::bad",
                });
                int exit = await GhcpCli.InvokeAsync(
                    ["m365", "install", "--json"], output, error, environment, OutboundGuard.Configure);
                await Assert.That(exit).IsEqualTo(1);
                await Assert.That(error.ToString()).Contains("HTTPS_PROXY");
                await Assert.That(output.ToString()).IsEqualTo("");
            }
        }
        finally
        {
            WindowsTestDirectory.Delete(home);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments(404)]
    [Arguments(500)]
    public async Task PrimaryHttpErrorFallsBackToV2WithNoticeFirst(int status, CancellationToken ct)
    {
        await using var mock = new NuGetMockFixture();
        (MsalRuntimePins.Entry pin, string packageHash) = await StartSyntheticAsync(
            mock, tls: false, primaryStatus: status, ct: ct);
        string home = WindowsTestDirectory.New();
        try
        {
            InstallRun run = await RunInstallAsync(
                home, new Dictionary<string, string>(StringComparer.Ordinal), mock, tls: false, pin,
                packageHash, trustNotice: true, ct: ct);
            await Assert.That(run.Exit).IsEqualTo(0);
            await Assert.That(run.Notices.Count).IsEqualTo(1);
            await Assert.That(run.Notices[0].Sequence).IsEqualTo(0);
            IReadOnlyList<MockNuGetRequest> requests = mock.Feed.Snapshot();
            await Assert.That(requests.Count).IsEqualTo(2);
            await Assert.That(requests[0].Sequence).IsEqualTo(1);
            await Assert.That(requests[0].Path.StartsWith("/v3-flatcontainer/", StringComparison.Ordinal)).IsTrue();
            await Assert.That(requests[1].Path.StartsWith("/api/v2/package/", StringComparison.Ordinal)).IsTrue();
            AssertInstalled(run.Output, home, pin);
            await Assert.That(File.Exists(FinalPath(home, pin))).IsTrue();
        }
        finally
        {
            WindowsTestDirectory.Delete(home);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments("follow")]
    [Arguments("http")]
    [Arguments("fourth")]
    [Arguments("outside")]
    public async Task DownloadRedirectPolicyFollowsAllowedHttpsAndRefusesInvalid(string scenario, CancellationToken ct)
    {
        await using var mock = new NuGetMockFixture();
        bool tls = scenario is "follow" or "fourth" or "outside";
        (MsalRuntimePins.Entry pin, string packageHash) = await StartSyntheticAsync(
            mock,
            tls,
            redirectCount: scenario switch
            {
                "follow" => 3,
                "http" => 1,
                "fourth" => 4,
                "outside" => 1,
                _ => 0,
            },
            redirectScheme: scenario == "http" ? "http" : null,
            redirectHost: scenario == "outside" ? "outside.test" : null,
            ct: ct);
        string home = WindowsTestDirectory.New();
        try
        {
            var variables = new Dictionary<string, string>(StringComparer.Ordinal);
            if (tls)
            {
                variables["GHCP_EXTRA_CA_CERTS"] = mock.RootAPath;
            }

            Func<Uri, bool> predicate = scenario == "outside"
                ? uri => uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                : _ => true;
            InstallRun run = await RunInstallAsync(
                home, variables, mock, tls, pin, packageHash, allowedRedirect: predicate, ct: ct);

            if (scenario == "follow")
            {
                await Assert.That(run.Exit).IsEqualTo(0);
                AssertInstalled(run.Output, home, pin);
                await Assert.That(mock.Feed.Snapshot().Count).IsEqualTo(4);
                await Assert.That(File.Exists(FinalPath(home, pin))).IsTrue();
            }
            else
            {
                await Assert.That(run.Exit).IsEqualTo(1);
                AssertUnavailable(run.Output, "could not read package: redirect");
                await AssertNoArtifacts(FinalPath(home, pin));
                if (scenario == "fourth")
                {
                    await Assert.That(mock.Feed.Snapshot().Count).IsEqualTo(4);
                }
            }
        }
        finally
        {
            WindowsTestDirectory.Delete(home);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments("connect")]
    [Arguments("socks")]
    [Arguments("off")]
    public async Task ProxyEnvRoutingAndOffMode(string mode, CancellationToken ct)
    {
        await using var mock = new NuGetMockFixture();
        (MsalRuntimePins.Entry pin, string packageHash) = await StartSyntheticAsync(mock, tls: true, ct: ct);
        string proxyLog = Path.Combine(mock.Home, "proxy.jsonl");
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, proxyLog);
        string home = WindowsTestDirectory.New();
        try
        {
            var variables = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["GHCP_EXTRA_CA_CERTS"] = mock.RootAPath,
            };
            if (mode == "connect")
            {
                variables["GHCP_USE_ENV_PROXY"] = "1";
                variables["HTTPS_PROXY"] = $"http://127.0.0.1:{proxy.Port}";
            }
            else if (mode == "socks")
            {
                variables["GHCP_USE_ENV_PROXY"] = "1";
                variables["ALL_PROXY"] = $"socks5://127.0.0.1:{proxy.Port}";
            }
            else
            {
                variables["HTTPS_PROXY"] = $"http://127.0.0.1:{proxy.Port}";
            }

            InstallRun run = await RunInstallAsync(home, variables, mock, tls: true, pin, packageHash, ct: ct);
            await Assert.That(run.Exit).IsEqualTo(0);
            AssertInstalled(run.Output, home, pin);
            await Assert.That(File.Exists(FinalPath(home, pin))).IsTrue();
            string authority = new Uri(mock.HttpsUrl).Authority;
            if (mode == "off")
            {
                await Assert.That(proxy.Entries.Count).IsEqualTo(0);
                await Assert.That(!File.Exists(proxyLog) || new FileInfo(proxyLog).Length == 0).IsTrue();
            }
            else
            {
                string method = mode == "connect" ? "CONNECT" : "SOCKS5";
                await Assert.That(proxy.Entries.Any(entry =>
                    entry.Method == method && entry.Authority == authority)).IsTrue();
                await Assert.That(File.ReadAllText(proxyLog).Contains(authority, StringComparison.Ordinal)).IsTrue();
            }
        }
        finally
        {
            WindowsTestDirectory.Delete(home);
        }
    }

    private static async Task<(MsalRuntimePins.Entry Pin, string PackageHash)> StartSyntheticAsync(
        NuGetMockFixture mock,
        bool tls,
        int? primaryStatus = null,
        int redirectCount = 0,
        string? redirectScheme = null,
        string? redirectHost = null,
        bool truncate = false,
        bool reset = false,
        CancellationToken ct = default)
    {
        (byte[] package, MsalRuntimePins.Entry pin, string hash) = SyntheticMsalPackage.Create();
        string packagePath = Path.Combine(mock.Home, "synthetic.nupkg");
        await File.WriteAllBytesAsync(packagePath, package, ct);
        await mock.StartAsync(new MockUpstreamOptions
        {
            Port = 0,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
            NuGetPackagePath = packagePath,
            NuGetPrimaryStatus = primaryStatus,
            NuGetRedirectCount = redirectCount,
            NuGetRedirectScheme = redirectScheme,
            NuGetRedirectHost = redirectHost,
            NuGetTruncate = truncate,
            NuGetReset = reset,
        }, tls: tls, ct: ct);
        return (pin, hash);
    }

    private static Action<IServiceCollection> BrokerServices(
        NuGetMockFixture mock,
        bool tls,
        MsalRuntimePins.Entry pin,
        string packageHash,
        Func<Uri, bool>? allowedRedirect = null) =>
        services => services.AddSingleton<MsalRuntimeM365TokenBroker>(provider =>
        {
            IAppDataLocation location = provider.GetRequiredService<IAppDataLocation>();
            MsalRuntimeHttpClient http = provider.GetRequiredService<MsalRuntimeHttpClient>();
            TimeProvider time = provider.GetRequiredService<TimeProvider>();
            var provisioner = new MsalRuntimeProvisioner(
                location.GetAppDirectory(),
                () => http(),
                time,
                pin: pin,
                fetchTimeout: TimeSpan.FromSeconds(10),
                backoff: TimeSpan.FromMinutes(10),
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: new Uri(mock.FeedUrl(false, tls)),
                fallbackFeed: new Uri(mock.FeedUrl(true, tls)),
                allowedRedirect: allowedRedirect,
                packageSha256: packageHash,
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) => new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version));
            return new MsalRuntimeM365TokenBroker(
                MsalRuntimeNative.Instance,
                provisioner,
                time,
                TimeSpan.FromSeconds(30),
                TimeSpan.FromSeconds(120));
        });

    private static async Task<InstallRun> RunInstallAsync(
        string home,
        Dictionary<string, string> variables,
        NuGetMockFixture mock,
        bool tls,
        MsalRuntimePins.Entry pin,
        string packageHash,
        Func<Uri, bool>? allowedRedirect = null,
        bool trustNotice = false,
        CancellationToken ct = default)
    {
        var allVariables = new Dictionary<string, string>(variables, StringComparer.Ordinal)
        {
            ["GHCP_HOME"] = home,
        };
        var environment = new TestHostEnvironment(home, allVariables);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var notices = new List<(string Text, long Sequence)>();
        using StringWriter error = trustNotice
            ? new NoticeWriter(mock.Feed, notices)
            : new StringWriter(CultureInfo.InvariantCulture);
        int exit = await GhcpCli.InvokeAsync(
            ["m365", "install", "--json"], output, error, environment, OutboundGuard.Configure,
            BrokerServices(mock, tls, pin, packageHash, allowedRedirect));
        return new InstallRun(exit, output.ToString(), error.ToString(), notices);
    }

    private static string FinalPath(string home, MsalRuntimePins.Entry pin) =>
        Path.Combine(home, "native", "msalruntime", MsalRuntimePins.Version, pin.Rid, "msalruntime.dll");

    private static void AssertInstalled(string output, string home, MsalRuntimePins.Entry pin)
    {
        using JsonDocument document = JsonDocument.Parse(output);
        JsonElement root = document.RootElement;
        if (!root.GetProperty("backend").GetString()!.Equals("msal", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("expected msal backend: " + output);
        }

        JsonElement state = root.GetProperty("installState");
        if (!state.GetProperty("kind").GetString()!.Equals("Installed", StringComparison.Ordinal)
            || !state.GetProperty("verified").GetBoolean()
            || !state.GetProperty("path").GetString()!.Equals(FinalPath(home, pin), StringComparison.OrdinalIgnoreCase)
            || !state.GetProperty("version").GetString()!.Equals(MsalRuntimePins.Version, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("unexpected install state: " + output);
        }
    }

    private static void AssertUnavailable(string output, string expectedCause)
    {
        using JsonDocument document = JsonDocument.Parse(output);
        JsonElement root = document.RootElement;
        if (!root.GetProperty("class").GetString()!.Equals("Unavailable", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("expected Unavailable: " + output);
        }

        string cause = root.GetProperty("cause").GetString() ?? "";
        if (!string.Equals(cause, expectedCause, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"unexpected failure cause: expected '{expectedCause}', got '{cause}': {output}");
        }
    }

    private static async Task AssertNoArtifacts(string finalPath)
    {
        await Assert.That(File.Exists(finalPath)).IsFalse();
        string? directory = Path.GetDirectoryName(finalPath);
        if (directory is not null && Directory.Exists(directory))
        {
            await AssertNoTempFiles(directory);
        }
    }

    private static async Task AssertNoTempFiles(string directory)
    {
        await Assert.That(Directory.EnumerateFiles(directory, ".tmp-*").Any()).IsFalse();
    }

    private sealed record InstallRun(
        int Exit, string Output, string Error, IReadOnlyList<(string Text, long Sequence)> Notices);

    private sealed class NoticeWriter(MockNuGetFeed feed, List<(string Text, long Sequence)> records)
        : StringWriter(CultureInfo.InvariantCulture)
    {
        public override void WriteLine(string? value)
        {
            if (value is not null && value.Contains("Microsoft Software License Terms", StringComparison.Ordinal))
            {
                records.Add((value, feed.CurrentSequence));
            }

            base.WriteLine(value);
        }
    }

    private sealed class NoticeLogger(MockNuGetFeed feed) : ILogger<M365BrokerCredential>
    {
        private int notices;

        public TaskCompletionSource<(string Text, long Sequence)> Notice { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int NoticeCount => Volatile.Read(ref notices);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(MicrosoftLogLevel logLevel) => true;

        public void Log<TState>(
            MicrosoftLogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            string text = formatter(state, exception);
            if (text.Contains("Microsoft Software License Terms", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref notices);
                Notice.TrySetResult((text, feed.CurrentSequence));
            }
        }
    }
}
