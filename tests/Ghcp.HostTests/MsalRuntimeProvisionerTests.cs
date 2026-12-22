using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using TUnit.Core.Enums;

namespace Ghcp.HostTests;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeProvisionerTests
{
    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task SyntheticPackageDownloadsVerifiesNoticeFirstAndInstallsOnlyPinnedEntry(CancellationToken ct)
    {
        await using var mock = new NuGetMockFixture();
        (byte[] package, MsalRuntimePins.Entry pin, string packageHash) = SyntheticMsalPackage.Create(
            extraEntries: ("other.dll", [1, 2, 3]));
        string packagePath = Path.Combine(mock.Home, "synthetic.nupkg");
        await File.WriteAllBytesAsync(packagePath, package, ct);
        await mock.StartAsync(new MockUpstreamOptions
        {
            Port = 0,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
            NuGetPackagePath = packagePath,
        }, ct: ct);
        using ServiceProvider clients = Clients();
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            var verifierCalls = new List<(string Path, AuthenticodeVerifier.RevocationMode Mode, bool Load)>();
            string? loadedPath = null;
            var clock = new FakeTimeProvider();
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => clients.GetRequiredService<MsalRuntimeHttpClient>()(),
                clock,
                pin: pin,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: new Uri(mock.FeedUrl(false)),
                fallbackFeed: new Uri(mock.FeedUrl(true)),
                packageSha256: packageHash,
                verifier: (path, _, mode, load) =>
                {
                    verifierCalls.Add((path, mode, load));
                    return new AuthenticodeVerifier.Outcome(true, false, null);
                },
                loaderFactory: (path, _) =>
                {
                    loadedPath = path;
                    return new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version);
                });
            var notices = new List<(string Text, long Sequence)>();
            M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(
                text => notices.Add((text, mock.Feed.CurrentSequence)), ct);
            await Assert.That(result.Failure).IsNull();
            await Assert.That(result.Value!.Kind).IsEqualTo(M365InstallKind.Installed);
            await Assert.That(result.Value.Verified).IsTrue();
            await Assert.That(result.Value.Path).IsEqualTo(provisioner.FinalPath);
            await Assert.That(notices.Count).IsEqualTo(1);
            await Assert.That(notices[0].Sequence).IsEqualTo(0);
            await Assert.That(notices[0].Text).Contains($"{MsalRuntimePins.PackageId} {MsalRuntimePins.Version}");
            await Assert.That(notices[0].Text).Contains("Microsoft Software License Terms");
            await Assert.That(mock.Feed.Snapshot().Count).IsGreaterThanOrEqualTo(1);
            await Assert.That(mock.Feed.Snapshot()[0].Path.StartsWith(
                "/v3-flatcontainer/microsoft.identity.client.nativeinterop/0.20.7/", StringComparison.Ordinal)).IsTrue();
            await Assert.That(verifierCalls.Count).IsGreaterThanOrEqualTo(1);
            await Assert.That(verifierCalls.All(call => !call.Load && call.Mode == AuthenticodeVerifier.RevocationMode.None)).IsTrue();
            await Assert.That(loadedPath).IsEqualTo(provisioner.FinalPath);
            await Assert.That((await File.ReadAllBytesAsync(provisioner.FinalPath, ct)).SequenceEqual(package))
                .IsFalse();
            await Assert.That((await File.ReadAllBytesAsync(provisioner.FinalPath, ct))
                .SequenceEqual(SyntheticMsalPackage.DefaultImage())).IsTrue();
            string finalDirectory = Path.GetDirectoryName(provisioner.FinalPath)!;
            await Assert.That(Directory.EnumerateFiles(finalDirectory).Select(Path.GetFileName).ToArray()
                .SequenceEqual(["msalruntime.dll"])).IsTrue();
            await Assert.That(provisioner.GetInstallState().Kind).IsEqualTo(M365InstallKind.Installed);
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task RealPinnedPackageInstallsWithProductionPinsAndVerifier(CancellationToken ct)
    {
        string packagePath = Path.Combine(
            HostFixture.RepoRoot(), "artifacts", "msalruntime",
            $"{MsalRuntimePins.PackageIdLower}.{MsalRuntimePins.Version}.nupkg");
        if (!File.Exists(packagePath))
        {
            throw new FileNotFoundException("Run msalruntime-fetch before the real package test.", packagePath);
        }

        await using var mock = new NuGetMockFixture();
        await mock.StartAsync(new MockUpstreamOptions
        {
            Port = 0,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
            NuGetPackagePath = packagePath,
        }, ct: ct);
        using ServiceProvider clients = Clients();
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => clients.GetRequiredService<MsalRuntimeHttpClient>()(),
                TimeProvider.System,
                pin: MsalRuntimePins.X64,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: new Uri(mock.FeedUrl(false)),
                fallbackFeed: new Uri(mock.FeedUrl(true)),
                packageSha256: MsalRuntimePins.PackageSha256);
            M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(null, ct);
            await Assert.That(result.Failure).IsNull();
            await Assert.That(result.Value!.Kind).IsEqualTo(M365InstallKind.Installed);
            await Assert.That(File.Exists(provisioner.FinalPath)).IsTrue();
            byte[] finalBytes = await File.ReadAllBytesAsync(provisioner.FinalPath, ct);
            await Assert.That(finalBytes.Length).IsEqualTo(MsalRuntimePins.X64.Length);
            await Assert.That(Convert.ToHexStringLower(SHA256.HashData(finalBytes)))
                .IsEqualTo(MsalRuntimePins.X64.FileSha256);
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments("nupkg-hash")]
    [Arguments("image-hash")]
    [Arguments("signature")]
    [Arguments("truncated")]
    [Arguments("reset")]
    [Arguments("oversize")]
    [Arguments("lying-length")]
    public async Task RefusedDownloadsAndVerificationLeaveNoFinalOrTempFile(string scenario, CancellationToken ct)
    {
        await using var mock = new NuGetMockFixture();
        (byte[] package, MsalRuntimePins.Entry pin, string packageHash) = SyntheticMsalPackage.Create();
        if (scenario == "image-hash")
        {
            pin = pin with { FileSha256 = new string('0', 64) };
        }

        string packagePath = Path.Combine(mock.Home, "synthetic.nupkg");
        await File.WriteAllBytesAsync(packagePath, package, ct);
        var template = new MockUpstreamOptions
        {
            Port = 0,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
            NuGetPackagePath = packagePath,
            NuGetTruncate = scenario == "truncated",
            NuGetReset = scenario == "reset",
            NuGetOversizeBytes = scenario is "oversize" or "lying-length" ? 1 : 0,
        };
        await mock.StartAsync(template, ct: ct);
        using ServiceProvider clients = Clients();
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            string hash = scenario == "nupkg-hash" ? new string('0', 64) : packageHash;
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                scenario == "lying-length"
                    ? () => new HttpClient(new LyingLengthHandler(package))
                    : () => clients.GetRequiredService<MsalRuntimeHttpClient>()(),
                TimeProvider.System,
                pin: pin,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: new Uri(mock.FeedUrl(false)),
                fallbackFeed: new Uri(mock.FeedUrl(true)),
                packageSha256: hash,
                verifier: scenario == "signature"
                    ? (_, _, _, _) => new AuthenticodeVerifier.Outcome(false, false, "policy refused test signature")
                    : (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) => new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version),
                limit: scenario is "oversize" or "lying-length" ? package.Length : null);
            M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(null, ct);
            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(File.Exists(provisioner.FinalPath)).IsFalse();
            if (Directory.Exists(Path.GetDirectoryName(provisioner.FinalPath)))
            {
                await Assert.That(Directory.EnumerateFiles(Path.GetDirectoryName(provisioner.FinalPath)!, ".tmp-*").Any())
                    .IsFalse();
            }

            if (scenario == "nupkg-hash")
            {
                await Assert.That(result.Failure!.Cause).IsEqualTo("nupkg pin mismatch");
            }
            else if (scenario == "image-hash")
            {
                await Assert.That(result.Failure!.Cause).IsEqualTo("Native image pin mismatch.");
            }
            else if (scenario == "signature")
            {
                await Assert.That(result.Failure!.Cause)
                    .IsEqualTo("signature verification failed: policy refused test signature");
            }
            else if (scenario == "truncated")
            {
                await Assert.That(result.Failure!.Cause).IsEqualTo("could not read package: length-mismatch");
            }
            else if (scenario == "reset")
            {
                await Assert.That(result.Failure!.Cause).IsEqualTo("could not read package: connection-reset");
            }
            else if (scenario is "oversize" or "lying-length")
            {
                await Assert.That(result.Failure!.Cause).IsEqualTo("could not read package: limit");
            }
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    private sealed class LyingLengthHandler(byte[] package) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] body = [.. package, 0];
            var content = new StreamContent(new MemoryStream(body, writable: false));
            content.Headers.ContentLength = package.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task TwoConcurrentInstallersYieldOneVerifiedFile(CancellationToken ct)
    {
        await using var mockA = new NuGetMockFixture();
        await using var mockB = new NuGetMockFixture();
        byte[] imageA = Enumerable.Repeat((byte)0xA1, 96).ToArray();
        byte[] imageB = Enumerable.Repeat((byte)0xB2, 96).ToArray();
        (byte[] packageA, MsalRuntimePins.Entry pinA, string packageHashA) = SyntheticMsalPackage.Create(imageA);
        (byte[] packageB, MsalRuntimePins.Entry pinB, string packageHashB) = SyntheticMsalPackage.Create(imageB);
        string packagePathA = Path.Combine(mockA.Home, "synthetic-a.nupkg");
        string packagePathB = Path.Combine(mockB.Home, "synthetic-b.nupkg");
        await File.WriteAllBytesAsync(packagePathA, packageA, ct);
        await File.WriteAllBytesAsync(packagePathB, packageB, ct);
        await mockA.StartAsync(new MockUpstreamOptions
        {
            Port = 0,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
            NuGetPackagePath = packagePathA,
        }, ct: ct);
        await mockB.StartAsync(new MockUpstreamOptions
        {
            Port = 0,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
            NuGetPackagePath = packagePathB,
        }, ct: ct);
        using ServiceProvider clients = Clients();
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            int loads = 0;
            int verifyCalls = 0;
            using var imageReady = new CountdownEvent(2);
            Func<string, nint, AuthenticodeVerifier.RevocationMode, bool, AuthenticodeVerifier.Outcome> verifier =
                (_, _, _, _) =>
                {
                    if (Interlocked.Increment(ref verifyCalls) <= 2)
                    {
                        imageReady.Signal();
                        if (!imageReady.Wait(TimeSpan.FromSeconds(5), ct))
                        {
                            throw new TimeoutException("concurrent image verification barrier expired");
                        }
                    }

                    return new AuthenticodeVerifier.Outcome(true, false, null);
                };
            MsalRuntimeProvisioner Create(NuGetMockFixture mock, MsalRuntimePins.Entry pin, string packageHash) => new(
                appDirectory,
                () => clients.GetRequiredService<MsalRuntimeHttpClient>()(),
                TimeProvider.System,
                pin: pin,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: new Uri(mock.FeedUrl(false)),
                fallbackFeed: new Uri(mock.FeedUrl(true)),
                packageSha256: packageHash,
                verifier: verifier,
                loaderFactory: (path, _) =>
                {
                    Interlocked.Increment(ref loads);
                    return new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version);
                });
            using var first = Create(mockA, pinA, packageHashA);
            using var second = Create(mockB, pinB, packageHashB);
            Task<M365BrokerResult<M365BackendInstallState>> one = first.InstallAsync(null, ct).AsTask();
            Task<M365BrokerResult<M365BackendInstallState>> two = second.InstallAsync(null, ct).AsTask();
            M365BrokerResult<M365BackendInstallState>[] results = await Task.WhenAll(one, two).WaitAsync(ct);
            await Assert.That(results.Count(outcome => outcome.Failure is null)).IsEqualTo(1);
            M365BrokerFailure loser = results.Single(outcome => outcome.Failure is not null).Failure!;
            await Assert.That(loser.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(loser.Cause).Contains("image pin mismatch");
            await Assert.That(File.Exists(first.FinalPath)).IsTrue();
            byte[] finalBytes = await File.ReadAllBytesAsync(first.FinalPath, ct);
            await Assert.That(finalBytes.SequenceEqual(imageA) || finalBytes.SequenceEqual(imageB)).IsTrue();
            await Assert.That(loads).IsEqualTo(1);
            await Assert.That(Directory.EnumerateFiles(Path.GetDirectoryName(first.FinalPath)!, ".tmp-*").Any())
                .IsFalse();
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task StaleTemporaryFilesAreCleanedAndLockedOnesKept(CancellationToken ct)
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
        using ServiceProvider clients = Clients();
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => clients.GetRequiredService<MsalRuntimeHttpClient>()(),
                time,
                pin: pin,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: new Uri(mock.FeedUrl(false)),
                fallbackFeed: new Uri(mock.FeedUrl(true)),
                packageSha256: packageHash,
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) => new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version));
            string finalDirectory = Path.GetDirectoryName(provisioner.FinalPath)!;
            WindowsTestDirectory.CreateProtectedTree(
                appDirectory, Path.GetRelativePath(appDirectory, finalDirectory));
            string stale = Path.Combine(finalDirectory, ".tmp-stale");
            string lockedPath = Path.Combine(finalDirectory, ".tmp-locked");
            string recent = Path.Combine(finalDirectory, ".tmp-recent");
            string live = Path.Combine(finalDirectory, $".tmp-{Environment.ProcessId}-{Guid.NewGuid():N}");
            string dead = Path.Combine(finalDirectory, $".tmp-{int.MaxValue}-{Guid.NewGuid():N}");
            await File.WriteAllBytesAsync(stale, [1, 2, 3], ct);
            await File.WriteAllBytesAsync(lockedPath, [4, 5, 6], ct);
            await File.WriteAllBytesAsync(recent, [7], ct);
            await File.WriteAllBytesAsync(live, [8], ct);
            await File.WriteAllBytesAsync(dead, [9], ct);
            DateTime boundary = time.GetUtcNow().UtcDateTime.AddMinutes(-2);
            File.SetLastWriteTimeUtc(recent, boundary);
            File.SetLastWriteTimeUtc(dead, boundary);
            foreach (string older in new[] { stale, lockedPath, live })
            {
                File.SetLastWriteTimeUtc(older, boundary.AddSeconds(-1));
            }

            using (var locked = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(null, ct);
                await Assert.That(result.Failure).IsNull();
                string remaining = string.Join(",", Directory.GetFiles(finalDirectory).Order(StringComparer.Ordinal));
                await Assert.That(remaining)
                    .IsEqualTo(string.Join(",", new[] { lockedPath, recent, live, provisioner.FinalPath }
                        .Order(StringComparer.Ordinal)));
            }
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task CorruptHeldFinalIsRefusedNeverLoadedAndUnlockedCorruptFinalIsReplaced(CancellationToken ct)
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
        using ServiceProvider clients = Clients();
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            var loadedPaths = new List<string>();
            MsalRuntimeProvisioner Create() => new(
                appDirectory,
                () => clients.GetRequiredService<MsalRuntimeHttpClient>()(),
                TimeProvider.System,
                pin: pin,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: new Uri(mock.FeedUrl(false)),
                fallbackFeed: new Uri(mock.FeedUrl(true)),
                packageSha256: packageHash,
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) =>
                {
                    loadedPaths.Add(path);
                    return new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version);
                });
            using var provisioner = Create();
            string finalDirectory = Path.GetDirectoryName(provisioner.FinalPath)!;
            WindowsTestDirectory.CreateProtectedTree(
                appDirectory, Path.GetRelativePath(appDirectory, finalDirectory));
            byte[] corrupt = [9, 8, 7, 6];
            await File.WriteAllBytesAsync(provisioner.FinalPath, corrupt, ct);
            using (var held = new FileStream(provisioner.FinalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                M365BrokerResult<M365BackendInstallState> refused = await provisioner.InstallAsync(null, ct);
                await Assert.That(refused.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
                await Assert.That(refused.Failure!.Cause).Contains("corrupt native file cannot be removed");
                await Assert.That(loadedPaths.Count).IsEqualTo(0);
            }

            await Assert.That((await File.ReadAllBytesAsync(provisioner.FinalPath, ct)).SequenceEqual(corrupt)).IsTrue();
            M365BrokerResult<M365BackendInstallState> replaced = await provisioner.InstallAsync(null, ct);
            await Assert.That(replaced.Failure).IsNull();
            await Assert.That(loadedPaths.Single()).IsEqualTo(provisioner.FinalPath);
            await Assert.That((await File.ReadAllBytesAsync(provisioner.FinalPath, ct))
                .SequenceEqual(SyntheticMsalPackage.DefaultImage())).IsTrue();
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task ClosedLoopbackPortFailsImmediatelyWithoutFileAndStallHonorsDeadlineBackoffAndCancellation(
        CancellationToken ct)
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
            NuGetStall = true,
        }, ct: ct);
        using ServiceProvider clients = Clients();
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            int closedPort;
            using (var listener = new TcpListener(IPAddress.Loopback, 0))
            {
                listener.Start();
                closedPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            }

            var clock = new ObservingFakeTimeProvider(DateTimeOffset.UnixEpoch);
            MsalRuntimeProvisioner Create(Uri primary, Uri fallback, TimeSpan? fetchTimeout = null) => new(
                appDirectory,
                () => clients.GetRequiredService<MsalRuntimeHttpClient>()(),
                clock,
                pin: pin,
                fetchTimeout: fetchTimeout ?? TimeSpan.FromSeconds(1),
                backoff: TimeSpan.FromMinutes(10),
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: primary,
                fallbackFeed: fallback,
                packageSha256: packageHash,
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) => new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version));
            using var closed = Create(
                new Uri($"http://127.0.0.1:{closedPort}/v3-flatcontainer/x"),
                new Uri($"http://127.0.0.1:{closedPort}/api/v2/package/x"));
            Task<M365BrokerResult<M365BackendInstallState>> closedTask = closed.InstallAsync(null, ct).AsTask();
            M365BrokerResult<M365BackendInstallState> closedResult = await closedTask.WaitAsync(ct);
            await Assert.That(closedResult.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(closedResult.Failure!.Cause).IsEqualTo("could not read package: connection");
            await Assert.That(File.Exists(closed.FinalPath)).IsFalse();

            using var stalled = Create(new Uri(mock.FeedUrl(false)), new Uri(mock.FeedUrl(true)));
            var requested = new TaskCompletionSource<MockNuGetRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
            mock.Feed.Recorded += request => requested.TrySetResult(request);
            long sequence = clock.TimerSequence;
            Task<M365BrokerResult<M365BackendInstallState>> stalledTask = stalled.InstallAsync(null, ct).AsTask();
            await requested.Task.WaitAsync(ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(1), sequence).WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(1));
            M365BrokerResult<M365BackendInstallState> timedOut = await stalledTask.WaitAsync(ct);
            await Assert.That(timedOut.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(timedOut.Failure!.Cause).IsEqualTo("could not read package: timeout");
            await Assert.That(File.Exists(stalled.FinalPath)).IsFalse();
            long sequenceAfterFailure = mock.Feed.CurrentSequence;
            M365BrokerResult<MsalRuntimeModule> acquired = await stalled.AcquireModuleAsync(ct);
            await Assert.That(acquired.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(mock.Feed.CurrentSequence).IsEqualTo(sequenceAfterFailure);
            clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromTicks(1));
            await Assert.That(stalled.GetInstallState().Kind).IsEqualTo(M365InstallKind.Failed);
            await Assert.That(mock.Feed.CurrentSequence).IsEqualTo(sequenceAfterFailure);
            clock.Advance(TimeSpan.FromTicks(1));
            await Assert.That(stalled.GetInstallState().Kind).IsEqualTo(M365InstallKind.NotInstalled);

            using var cancelled = Create(new Uri(mock.FeedUrl(false)), new Uri(mock.FeedUrl(true)), fetchTimeout: TimeSpan.FromMinutes(5));
            var cancelRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            mock.Feed.Recorded += _ => cancelRequested.TrySetResult();
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task<M365BrokerResult<M365BackendInstallState>> cancelTask = cancelled.InstallAsync(null, cancellation.Token).AsTask();
            await cancelRequested.Task.WaitAsync(ct);
            await cancellation.CancelAsync();
            M365BrokerResult<M365BackendInstallState> cancelledResult = await cancelTask.WaitAsync(ct);
            await Assert.That(cancelledResult.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(File.Exists(cancelled.FinalPath)).IsFalse();
            if (Directory.Exists(Path.GetDirectoryName(cancelled.FinalPath)))
            {
                await Assert.That(Directory.EnumerateFiles(Path.GetDirectoryName(cancelled.FinalPath)!, ".tmp-*").Any())
                    .IsFalse();
            }
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task DisposeCancelsInFlightInstallAndRejectsPostDisposeUse(CancellationToken ct)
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
            NuGetStall = true,
        }, ct: ct);
        using ServiceProvider clients = Clients();
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            int loads = 0;
            var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => clients.GetRequiredService<MsalRuntimeHttpClient>()(),
                TimeProvider.System,
                pin: pin,
                fetchTimeout: TimeSpan.FromMinutes(5),
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: new Uri(mock.FeedUrl(false)),
                fallbackFeed: new Uri(mock.FeedUrl(true)),
                packageSha256: packageHash,
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) =>
                {
                    Interlocked.Increment(ref loads);
                    return new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version);
                });
            var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            mock.Feed.Recorded += _ => requested.TrySetResult();
            Task<M365BrokerResult<M365BackendInstallState>> install = provisioner.InstallAsync(null, ct).AsTask();
            await requested.Task.WaitAsync(ct);

            provisioner.Dispose();
            M365BrokerResult<M365BackendInstallState> cancelled = await install.WaitAsync(ct);

            await Assert.That(cancelled.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(Volatile.Read(ref loads)).IsEqualTo(0);
            await Assert.That(File.Exists(provisioner.FinalPath)).IsFalse();
            if (Directory.Exists(Path.GetDirectoryName(provisioner.FinalPath)))
            {
                await Assert.That(Directory.EnumerateFiles(Path.GetDirectoryName(provisioner.FinalPath)!, ".tmp-*").Any())
                    .IsFalse();
            }

            bool installRejected = false;
            try
            {
                _ = await provisioner.InstallAsync(null, ct);
            }
            catch (ObjectDisposedException)
            {
                installRejected = true;
            }

            bool acquireRejected = false;
            try
            {
                _ = await provisioner.AcquireModuleAsync(ct);
            }
            catch (ObjectDisposedException)
            {
                acquireRejected = true;
            }

            await Assert.That((installRejected, acquireRejected)).IsEqualTo((true, true));
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task DeclaredLengthMismatchAndInflatedOverrunAreRefusedAndLeaveNoFile(CancellationToken ct)
    {
        await using var mock = new NuGetMockFixture();
        byte[] image = SyntheticMsalPackage.DefaultImage();
        (_, MsalRuntimePins.Entry basePin, _) = SyntheticMsalPackage.Create(image);
        // Declared length differs from pin before inflating.
        byte[] package = SyntheticMsalPackage.Zip(("runtimes/win-x64/native/msalruntime.dll", image));
        byte[] mismatched = package.ToArray();
        // The extra-entry test's package declares the same length; use an explicit smaller pin.
        MsalRuntimePins.Entry smaller = basePin with { Length = basePin.Length - 1 };
        string packagePath = Path.Combine(mock.Home, "synthetic.nupkg");
        await File.WriteAllBytesAsync(packagePath, mismatched, ct);
        await mock.StartAsync(new MockUpstreamOptions
        {
            Port = 0,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
            NuGetPackagePath = packagePath,
        }, ct: ct);
        using ServiceProvider clients = Clients();
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => clients.GetRequiredService<MsalRuntimeHttpClient>()(),
                TimeProvider.System,
                pin: smaller,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: new Uri(mock.FeedUrl(false)),
                fallbackFeed: new Uri(mock.FeedUrl(true)),
                packageSha256: Convert.ToHexStringLower(SHA256.HashData(mismatched)),
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) => new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version));
            M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(null, ct);
            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(result.Failure!.Cause).Contains("length mismatch");
            await Assert.That(File.Exists(provisioner.FinalPath)).IsFalse();
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task InflatedEntryPastPinnedLengthIsStoppedAtLengthPlusOne(CancellationToken ct)
    {
        await using var mock = new NuGetMockFixture();
        byte[] image = SyntheticMsalPackage.DefaultImage();
        (byte[] package, MsalRuntimePins.Entry basePin, _) = SyntheticMsalPackage.Create(image);
        byte[] overrun = SyntheticMsalPackage.WithDeclaredUncompressedLength(package, basePin.Length - 1);
        MsalRuntimePins.Entry pin = basePin with
        {
            Length = basePin.Length - 1,
            FileSha256 = Convert.ToHexStringLower(SHA256.HashData(image)),
        };
        string packagePath = Path.Combine(mock.Home, "overrun.nupkg");
        await File.WriteAllBytesAsync(packagePath, overrun, ct);
        await mock.StartAsync(new MockUpstreamOptions
        {
            Port = 0,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
            NuGetPackagePath = packagePath,
        }, ct: ct);
        using ServiceProvider clients = Clients();
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => clients.GetRequiredService<MsalRuntimeHttpClient>()(),
                TimeProvider.System,
                pin: pin,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: new Uri(mock.FeedUrl(false)),
                fallbackFeed: new Uri(mock.FeedUrl(true)),
                packageSha256: Convert.ToHexStringLower(SHA256.HashData(overrun)),
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) => new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version));
            M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(null, ct);
            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(result.Failure!.Cause).Contains("Inflated native entry length mismatch");
            await Assert.That(File.Exists(provisioner.FinalPath)).IsFalse();
            if (Directory.Exists(Path.GetDirectoryName(provisioner.FinalPath)))
            {
                await Assert.That(Directory.EnumerateFiles(Path.GetDirectoryName(provisioner.FinalPath)!, ".tmp-*").Any())
                    .IsFalse();
            }
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task Arm64PinnedEntryKeepsArm64FileName(CancellationToken ct)
    {
        await using var mock = new NuGetMockFixture();
        (byte[] package, MsalRuntimePins.Entry pin, string packageHash) = SyntheticMsalPackage.Create(rid: "win-arm64");
        string packagePath = Path.Combine(mock.Home, "synthetic.nupkg");
        await File.WriteAllBytesAsync(packagePath, package, ct);
        await mock.StartAsync(new MockUpstreamOptions
        {
            Port = 0,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
            NuGetPackagePath = packagePath,
        }, ct: ct);
        using ServiceProvider clients = Clients();
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => clients.GetRequiredService<MsalRuntimeHttpClient>()(),
                TimeProvider.System,
                pin: pin,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: new Uri(mock.FeedUrl(false)),
                fallbackFeed: new Uri(mock.FeedUrl(true)),
                packageSha256: packageHash,
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) => new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version));
            M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(null, ct);
            await Assert.That(result.Failure).IsNull();
            await Assert.That(Path.GetFileName(provisioner.FinalPath)).IsEqualTo("msalruntime_arm64.dll");
            await Assert.That(File.Exists(provisioner.FinalPath)).IsTrue();
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    private static ServiceProvider Clients()
    {
        var services = new ServiceCollection();
        CopilotHttpClientSetup.AddUpstreamClients(services, null, null, OutboundGuard.Configure, null);
        return services.BuildServiceProvider();
    }
}
