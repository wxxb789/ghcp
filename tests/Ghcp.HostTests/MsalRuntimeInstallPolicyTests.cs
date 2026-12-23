using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;
using TUnit.Core.Enums;

namespace Ghcp.HostTests;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeInstallPolicyTests
{
    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments("acquire")]
    [Arguments("existing")]
    [Arguments("collision")]
    public async Task OnlyNewImageUsesOnlineRevocation(string scenario, CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        var calls = new List<(bool Final, AuthenticodeVerifier.RevocationMode Mode, bool Load)>();
        using MsalRuntimeProvisioner provisioner = fixture.Create((path, _, mode, load) =>
        {
            bool final = Path.GetFileName(path) == "msalruntime.dll";
            calls.Add((final, mode, load));
            if (scenario == "collision" && !final)
            {
                File.Copy(path, Path.Combine(Path.GetDirectoryName(path)!, "msalruntime.dll"));
            }

            return new AuthenticodeVerifier.Outcome(true, false, null);
        });
        if (scenario != "collision")
        {
            WindowsTestDirectory.CreateProtectedTree(
                fixture.Directory,
                Path.GetRelativePath(fixture.Directory, Path.GetDirectoryName(provisioner.FinalPath)!));
            await File.WriteAllBytesAsync(provisioner.FinalPath, SyntheticMsalPackage.DefaultImage(), ct);
        }

        M365BrokerFailure? failure = scenario == "acquire"
            ? (await provisioner.AcquireModuleAsync(ct)).Failure
            : (await provisioner.InstallAsync(null, ct)).Failure;
        var online = AuthenticodeVerifier.RevocationMode.Online;
        (bool, AuthenticodeVerifier.RevocationMode, bool)[] expected = scenario == "collision"
            ? [(false, online, false), (true, online, true)]
            : [(true, online, true)];
        await Assert.That(failure).IsNull();
        await Assert.That(string.Join(";", calls)).IsEqualTo(string.Join(";", expected));
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task InstallReportsRevocationOfflineAfterTheLicenseNotice(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        using MsalRuntimeProvisioner provisioner = fixture.Create((_, _, mode, load) =>
            AuthenticodeVerifier.MapResult(unchecked((int)0x80092013), mode, load));
        var notices = new List<string>();
        var result = await provisioner.InstallAsync(notices.Add, ct);
        string license = "ghcp fetches " + MsalRuntimePins.PackageId + " " + MsalRuntimePins.Version +
            " from nuget.org under the Microsoft Software License Terms: https://www.nuget.org/packages/" +
            MsalRuntimePins.PackageId + "/" + MsalRuntimePins.Version + "/License";
        await Assert.That((result.Failure, result.Value?.Kind, string.Join("\n", notices)))
            .IsEqualTo(((M365BrokerFailure?)null, (M365InstallKind?)M365InstallKind.Installed,
                license + "\nMSALRuntime signature warning: revocation could not be checked"));
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task ConcurrentInstallerDoesNotDeletePeersClosedPackage(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        using MsalRuntimeProvisioner first = fixture.Create((path, _, _, load) =>
        {
            if (!load && Path.GetFileName(path) != "msalruntime.dll")
            {
                string package = Directory.GetFiles(Path.GetDirectoryName(path)!, ".tmp-*")
                    .Single(candidate => candidate != path);
                ready.TrySetResult(package);
                resume.Wait(ct);
            }

            return new AuthenticodeVerifier.Outcome(true, false, null);
        });
        using MsalRuntimeProvisioner second = fixture.Create((_, _, _, _) =>
            new AuthenticodeVerifier.Outcome(true, false, null));
        Task<M365BrokerResult<M365BackendInstallState>> pending = Task.Run(
            async () => await first.InstallAsync(null, ct), ct);
        M365BrokerResult<M365BackendInstallState> other;
        bool peerPackagePresent;
        try
        {
            string peerPackage = await ready.Task.WaitAsync(ct);
            other = await second.InstallAsync(null, ct);
            peerPackagePresent = File.Exists(peerPackage);
        }
        finally
        {
            resume.Set();
            await pending;
        }

        var firstResult = await pending;
        string remaining = string.Join(",", Directory.GetFiles(Path.GetDirectoryName(first.FinalPath)!)
            .Select(Path.GetFileName).Order());
        await Assert.That((peerPackagePresent, firstResult.Value?.Kind, other.Value?.Kind, remaining))
            .IsEqualTo((true, (M365InstallKind?)M365InstallKind.Installed,
                (M365InstallKind?)M365InstallKind.Installed, "msalruntime.dll"));
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task FirstCallerCancellationDoesNotCancelSharedInstallForRemainingWaiter(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using MsalRuntimeProvisioner provisioner = fixture.Create((path, _, _, _) =>
        {
            if (Path.GetFileName(path) != "msalruntime.dll")
            {
                entered.Set();
                release.Wait(ct);
            }

            return new AuthenticodeVerifier.Outcome(true, false, null);
        });
        using var cancellation = new CancellationTokenSource();
        Task<M365BrokerResult<M365BackendInstallState>> first =
            provisioner.InstallAsync(null, cancellation.Token).AsTask();
        await Task.Run(() => entered.Wait(ct), ct);
        Task<M365BrokerResult<M365BackendInstallState>> second =
            provisioner.InstallAsync(null, ct).AsTask();
        await cancellation.CancelAsync();
        await Assert.That(async () => await first.WaitAsync(ct)).Throws<OperationCanceledException>();

        release.Set();
        M365BrokerResult<M365BackendInstallState> secondResult = await second.WaitAsync(ct);
        await Assert.That(secondResult.Failure).IsNull();
        await Assert.That(secondResult.Value!.Kind).IsEqualTo(M365InstallKind.Installed);
        await Assert.That(provisioner.GetInstallState().Kind).IsEqualTo(M365InstallKind.Installed);
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task UntrustedAppDirectoryIsRejectedBeforeCreatingOrCleaningNativeFiles(CancellationToken ct)
    {
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => throw new InvalidOperationException("no client expected"),
                TimeProvider.System);
            string finalDirectory = Path.GetDirectoryName(provisioner.FinalPath)!;
            WindowsTestDirectory.CreateProtectedTree(
                appDirectory, Path.GetRelativePath(appDirectory, finalDirectory));
            string stale = Path.Combine(finalDirectory, ".tmp-stale");
            await File.WriteAllBytesAsync(stale, [1, 2, 3], ct);
            File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-2));
            var security = new DirectoryInfo(appDirectory).GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            new DirectoryInfo(appDirectory).SetAccessControl(security);

            M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(null, ct);

            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(result.Failure?.Cause).Contains("ancestor " + appDirectory);
            await Assert.That(result.Failure?.Cause).Contains("ace-dangerous-rights");
            await Assert.That(File.Exists(stale)).IsTrue();
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task DisposeReturnsImmediatelyWhileInstallIsStuckInVerification(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var provisioner = fixture.Create((path, _, _, _) =>
        {
            if (Path.GetFileName(path) != "msalruntime.dll")
            {
                entered.Set();
                release.Wait(ct);
            }

            return new AuthenticodeVerifier.Outcome(true, false, null);
        });
        Task<M365BrokerResult<M365BackendInstallState>> install = provisioner.InstallAsync(null, ct).AsTask();
        await Task.Run(() => entered.Wait(ct), ct);

        Task dispose = Task.Run(provisioner.Dispose, ct);
        bool finished = dispose.Wait(TimeSpan.FromSeconds(1), ct);
        release.Set();
        M365BrokerResult<M365BackendInstallState> result = await install.WaitAsync(ct);
        await dispose.WaitAsync(ct);

        await Assert.That(finished).IsTrue();
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
        await Assert.That(result.Failure?.Cause).IsEqualTo("MSALRuntime provisioner disposed");
        await Assert.That(File.Exists(provisioner.FinalPath)).IsFalse();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task LastCallerCancellationReturnsImmediatelyWhileVerificationIsBlocked(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using MsalRuntimeProvisioner provisioner = fixture.Create((path, _, _, _) =>
        {
            if (Path.GetFileName(path) != "msalruntime.dll")
            {
                entered.Set();
                release.Wait(ct);
            }

            return new AuthenticodeVerifier.Outcome(true, false, null);
        });
        using var cancellation = new CancellationTokenSource();
        Task<M365BrokerResult<M365BackendInstallState>> install =
            provisioner.InstallAsync(null, cancellation.Token).AsTask();
        await Task.Run(() => entered.Wait(ct), ct);
        await cancellation.CancelAsync();
        try
        {
            await Assert.That(async () => await install.WaitAsync(TimeSpan.FromSeconds(1), TimeProvider.System, ct))
                .Throws<OperationCanceledException>();
        }
        finally
        {
            release.Set();
        }

        await WaitUntilAsync(() => provisioner.ActiveInstalls == 0, ct);
        await Assert.That(provisioner.GetInstallState().Kind).IsEqualTo(M365InstallKind.NotInstalled);
        await Assert.That(File.Exists(provisioner.FinalPath)).IsFalse();
        string? finalDirectory = Path.GetDirectoryName(provisioner.FinalPath);
        if (Directory.Exists(finalDirectory))
        {
            await Assert.That(Directory.EnumerateFiles(finalDirectory, ".tmp-*").Any()).IsFalse();
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task RetryAfterLastWaiterCancellationStartsFreshFlightAndSucceeds(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int notices = 0;
        using MsalRuntimeProvisioner provisioner = fixture.Create((_, _, _, _) =>
            new AuthenticodeVerifier.Outcome(true, false, null));
        using var cancellation = new CancellationTokenSource();
        Task<M365BrokerResult<M365BackendInstallState>> first = provisioner.InstallAsync(
            _ =>
            {
                if (Interlocked.Increment(ref notices) == 1)
                {
                    entered.Set();
                    release.Wait(ct);
                }
            },
            cancellation.Token).AsTask();
        await Task.Run(() => entered.Wait(ct), ct);
        try
        {
            await cancellation.CancelAsync();
            await Assert.That(async () => await first.WaitAsync(TimeSpan.FromSeconds(1), TimeProvider.System, ct))
                .Throws<OperationCanceledException>();
            M365BrokerResult<M365BackendInstallState> retry =
                await provisioner.InstallAsync(null, ct).AsTask().WaitAsync(ct);
            await Assert.That(retry.Failure).IsNull();
            await Assert.That(retry.Value?.Kind).IsEqualTo(M365InstallKind.Installed);
            await Assert.That(entered.IsSet).IsTrue();
        }
        finally
        {
            release.Set();
            await WaitUntilAsync(() => provisioner.ActiveInstalls == 0, ct);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task CancelledLastWaiterDoesNotPublishVerifiedCachedImage(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using MsalRuntimeProvisioner provisioner = fixture.Create((path, _, _, load) =>
        {
            if (load && Path.GetFileName(path) == "msalruntime.dll")
            {
                entered.Set();
                release.Wait(ct);
            }

            return new AuthenticodeVerifier.Outcome(true, false, null);
        });
        WindowsTestDirectory.CreateProtectedTree(
            fixture.Directory,
            Path.GetRelativePath(fixture.Directory, Path.GetDirectoryName(provisioner.FinalPath)!));
        await File.WriteAllBytesAsync(provisioner.FinalPath, SyntheticMsalPackage.DefaultImage(), ct);
        using var cancellation = new CancellationTokenSource();
        Task<M365BrokerResult<M365BackendInstallState>> install =
            provisioner.InstallAsync(null, cancellation.Token).AsTask();
        await Task.Run(() => entered.Wait(ct), ct);
        await cancellation.CancelAsync();
        await Assert.That(async () => await install.WaitAsync(TimeSpan.FromSeconds(1), TimeProvider.System, ct))
            .Throws<OperationCanceledException>();
        release.Set();

        await WaitUntilAsync(() => provisioner.ActiveInstalls == 0, ct);
        await Assert.That(provisioner.GetInstallState().Kind).IsEqualTo(M365InstallKind.NotInstalled);
        await Assert.That(File.Exists(provisioner.FinalPath)).IsTrue();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task CancelledNewDownloadFlightDoesNotPublishLoadedModule(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using MsalRuntimeProvisioner provisioner = fixture.Create(
            (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
            (path, _) =>
            {
                entered.Set();
                release.Wait(ct);
                return new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version);
            });
        using var cancellation = new CancellationTokenSource();
        Task<M365BrokerResult<M365BackendInstallState>> install =
            provisioner.InstallAsync(null, cancellation.Token).AsTask();
        await Task.Run(() => entered.Wait(ct), ct);
        await cancellation.CancelAsync();
        await Assert.That(async () => await install.WaitAsync(TimeSpan.FromSeconds(1), TimeProvider.System, ct))
            .Throws<OperationCanceledException>();
        try
        {
            release.Set();
            await WaitUntilAsync(() => provisioner.ActiveInstalls == 0, ct);
            await Assert.That(provisioner.GetInstallState().Kind).IsEqualTo(M365InstallKind.NotInstalled);
            await Assert.That(File.Exists(provisioner.FinalPath)).IsTrue();
        }
        finally
        {
            release.Set();
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task DetachedCancelledFlightDoesNotOverwriteNewerFlightFailure(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int notices = 0;
        using MsalRuntimeProvisioner provisioner = fixture.Create((_, _, _, _) =>
            throw new InvalidOperationException("newer flight failure"));
        using var cancellation = new CancellationTokenSource();
        Task<M365BrokerResult<M365BackendInstallState>> first = provisioner.InstallAsync(
            _ =>
            {
                if (Interlocked.Increment(ref notices) == 1)
                {
                    entered.Set();
                    release.Wait(ct);
                }
            },
            cancellation.Token).AsTask();
        await Task.Run(() => entered.Wait(ct), ct);
        await cancellation.CancelAsync();
        await Assert.That(async () => await first.WaitAsync(TimeSpan.FromSeconds(1), TimeProvider.System, ct))
            .Throws<OperationCanceledException>();

        try
        {
            await Assert.That(provisioner.GetInstallState().Kind).IsEqualTo(M365InstallKind.NotInstalled);
            M365BrokerResult<M365BackendInstallState> second =
                await provisioner.InstallAsync(null, ct).AsTask().WaitAsync(ct);
            await Assert.That(second.Failure?.Cause).IsEqualTo("newer flight failure");
            await WaitUntilAsync(() => provisioner.GetInstallState().Kind == M365InstallKind.Failed, ct);

            release.Set();
            await WaitUntilAsync(() => provisioner.ActiveInstalls == 0, ct);
            M365BackendInstallState settled = provisioner.GetInstallState();
            await Assert.That((settled.Kind, settled.Cause))
                .IsEqualTo((M365InstallKind.Failed, (string?)"newer flight failure"));
        }
        finally
        {
            release.Set();
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments("path")]
    [Arguments("acl")]
    [Arguments("load")]
    [Arguments("share")]
    public async Task AcquireKeepsThePinnedImageWhenLoadingFailsForANonCorruptionReason(
        string failure, CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        bool unloadable = false;
        using MsalRuntimeProvisioner provisioner = fixture.Create(
            (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
            (path, _) =>
            {
                if (unloadable)
                {
                    throw LoadFailure(failure);
                }

                return new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version);
            });
        byte[] image = SyntheticMsalPackage.DefaultImage();
        WindowsTestDirectory.CreateProtectedTree(
            fixture.Directory,
            Path.GetRelativePath(fixture.Directory, Path.GetDirectoryName(provisioner.FinalPath)!));
        await File.WriteAllBytesAsync(provisioner.FinalPath, image, ct);
        unloadable = true;
        using FileStream? held = failure == "share"
            ? new FileStream(provisioner.FinalPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)
            : null;

        M365BrokerResult<MsalRuntimeModule> result = await provisioner.AcquireModuleAsync(ct);

        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
        if (failure == "share")
        {
            await Assert.That(result.Failure!.Cause).Contains("could not open native file");
        }

        held?.Dispose();
        await Assert.That(File.Exists(provisioner.FinalPath)).IsTrue();
        await Assert.That((await File.ReadAllBytesAsync(provisioner.FinalPath, ct)).SequenceEqual(image)).IsTrue();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments("hash")]
    [Arguments("signature")]
    public async Task AcquireDeletesThePinnedImageOnlyWhenItsHashOrSignatureFails(
        string failure, CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        using MsalRuntimeProvisioner provisioner = fixture.Create(
            failure == "signature"
                ? (path, _, _, _) => Path.GetFileName(path) == "msalruntime.dll"
                    ? new AuthenticodeVerifier.Outcome(false, false, "policy refused test signature")
                    : new AuthenticodeVerifier.Outcome(true, false, null)
                : (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null));
        WindowsTestDirectory.CreateProtectedTree(
            fixture.Directory,
            Path.GetRelativePath(fixture.Directory, Path.GetDirectoryName(provisioner.FinalPath)!));
        byte[] image = failure == "hash" ? [9, 8, 7, 6] : SyntheticMsalPackage.DefaultImage();
        await File.WriteAllBytesAsync(provisioner.FinalPath, image, ct);

        M365BrokerResult<MsalRuntimeModule> result = await provisioner.AcquireModuleAsync(ct);

        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
        await Assert.That(File.Exists(provisioner.FinalPath)).IsFalse();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task ReadOnlyCheckReportsARejectedImageAndLeavesItForTheInstallToReplace(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        using MsalRuntimeProvisioner provisioner = fixture.Create((path, _, _, _) =>
            Path.GetFileName(path) == "msalruntime.dll"
                ? new AuthenticodeVerifier.Outcome(false, false, "policy refused test signature")
                : new AuthenticodeVerifier.Outcome(true, false, null));
        WindowsTestDirectory.CreateProtectedTree(
            fixture.Directory,
            Path.GetRelativePath(fixture.Directory, Path.GetDirectoryName(provisioner.FinalPath)!));
        await File.WriteAllBytesAsync(provisioner.FinalPath, SyntheticMsalPackage.DefaultImage(), ct);

        M365BrokerResult<MsalRuntimeModule> reported = await provisioner.CheckModuleAsync(ct);

        // Reporting the state never deletes the image and never starts a backoff: a later install is
        // the only thing that replaces the rejected bytes.
        await Assert.That(reported.Failure?.Class).IsEqualTo(M365FailureClass.Installable);
        await Assert.That(reported.Failure!.Cause).Contains("policy refused test signature");
        await Assert.That(File.Exists(provisioner.FinalPath)).IsTrue();
        await Assert.That(provisioner.GetInstallState().Kind).IsEqualTo(M365InstallKind.NotInstalled);

        M365BrokerResult<MsalRuntimeModule> active = await provisioner.AcquireModuleAsync(ct);

        await Assert.That(active.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
        await Assert.That(File.Exists(provisioner.FinalPath)).IsFalse();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task ReadOnlyCheckReportsAnUnprotectedNativeDaclWithoutRepairingIt(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        using MsalRuntimeProvisioner provisioner = fixture.Create((_, _, _, _) =>
            new AuthenticodeVerifier.Outcome(true, false, null));
        WindowsTestDirectory.CreateProtectedTree(
            fixture.Directory,
            Path.GetRelativePath(fixture.Directory, Path.GetDirectoryName(provisioner.FinalPath)!));
        await File.WriteAllBytesAsync(provisioner.FinalPath, SyntheticMsalPackage.DefaultImage(), ct);
        string native = Path.Combine(fixture.Directory, "native");
        var security = new DirectoryInfo(native).GetAccessControl();
        security.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.Modify | FileSystemRights.ReadAndExecute,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        new DirectoryInfo(native).SetAccessControl(security);
        string found = NativeDacl(native);

        M365BrokerResult<MsalRuntimeModule> reported = await provisioner.CheckModuleAsync(ct);

        // Reporting verifies the descriptor and never writes it: the install that would repair it is
        // offered instead, and the DACL on disk is exactly the one this probe found.
        await Assert.That(reported.Failure?.Class).IsEqualTo(M365FailureClass.Installable);
        await Assert.That(reported.Failure!.Cause).Contains("native directory permissions");
        await Assert.That(NativeDacl(native)).IsEqualTo(found);
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task CancelledReportNeverSuggestsAnInstallTheCallerCannotWaitFor(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        using MsalRuntimeProvisioner provisioner = fixture.Create((_, _, _, _) =>
            new AuthenticodeVerifier.Outcome(true, false, null));
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        M365BrokerResult<MsalRuntimeModule> reported = await provisioner.CheckModuleAsync(cancellation.Token);

        // No image is installed, but a caller that is already gone gets its own cancellation, not an install.
        await Assert.That(reported.Failure?.Class).IsEqualTo(M365FailureClass.Cancelled);
        await Assert.That(reported.Value).IsNull();
    }

    private static string NativeDacl(string path) =>
        new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access)
            .GetSecurityDescriptorSddlForm(AccessControlSections.Access);

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task AcquireBlocksConcurrentReplacementDuringVerificationAndRemovesRejectedFile(CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        string? moveFailure = null;
        using MsalRuntimeProvisioner provisioner = fixture.Create((path, _, _, _) =>
        {
            if (Path.GetFileName(path) == "msalruntime.dll")
            {
                string directory = Path.GetDirectoryName(path)!;
                string backup = Path.Combine(directory, "old-" + Guid.NewGuid().ToString("N"));
                try
                {
                    File.Move(path, backup);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    moveFailure = ex.GetType().Name;
                }

                return new AuthenticodeVerifier.Outcome(false, false, "policy refused test signature");
            }

            return new AuthenticodeVerifier.Outcome(true, false, null);
        });
        WindowsTestDirectory.CreateProtectedTree(
            fixture.Directory,
            Path.GetRelativePath(fixture.Directory, Path.GetDirectoryName(provisioner.FinalPath)!));
        await File.WriteAllBytesAsync(provisioner.FinalPath, SyntheticMsalPackage.DefaultImage(), ct);

        M365BrokerResult<MsalRuntimeModule> result = await provisioner.AcquireModuleAsync(ct);

        await Assert.That(moveFailure).IsNotNull();
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
        await Assert.That(File.Exists(provisioner.FinalPath)).IsFalse();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments("path")]
    [Arguments("acl")]
    [Arguments("load")]
    [Arguments("share")]
    public async Task InstallKeepsThePinnedImageWhenLoadingFailsForANonCorruptionReason(
        string failure, CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        using MsalRuntimeProvisioner provisioner = fixture.Create(
            (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
            (_, _) => throw LoadFailure(failure));
        byte[] image = SyntheticMsalPackage.DefaultImage();
        WindowsTestDirectory.CreateProtectedTree(
            fixture.Directory,
            Path.GetRelativePath(fixture.Directory, Path.GetDirectoryName(provisioner.FinalPath)!));
        await File.WriteAllBytesAsync(provisioner.FinalPath, image, ct);
        using FileStream? held = failure == "share"
            ? new FileStream(provisioner.FinalPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)
            : null;

        M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(null, ct);

        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
        if (failure == "share")
        {
            await Assert.That(result.Failure!.Cause).Contains("could not open native file");
        }

        held?.Dispose();
        await Assert.That(File.Exists(provisioner.FinalPath)).IsTrue();
        await Assert.That((await File.ReadAllBytesAsync(provisioner.FinalPath, ct)).SequenceEqual(image)).IsTrue();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments("hash")]
    [Arguments("signature")]
    public async Task InstallReplacesThePinnedImageOnlyWhenItsHashOrSignatureFails(
        string failure, CancellationToken ct)
    {
        await using var fixture = new InstallFixture();
        await fixture.StartAsync(ct);
        int rejections = 0;
        using MsalRuntimeProvisioner provisioner = fixture.Create(
            failure == "signature"
                ? (path, _, _, _) => Path.GetFileName(path) == "msalruntime.dll"
                    ? Reject()
                    : new AuthenticodeVerifier.Outcome(true, false, null)
                : (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null));
        WindowsTestDirectory.CreateProtectedTree(
            fixture.Directory,
            Path.GetRelativePath(fixture.Directory, Path.GetDirectoryName(provisioner.FinalPath)!));
        byte[] image = failure == "hash" ? [9, 8, 7, 6] : SyntheticMsalPackage.DefaultImage();
        await File.WriteAllBytesAsync(provisioner.FinalPath, image, ct);

        M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(null, ct);

        await Assert.That((result.Failure, result.Value?.Kind))
            .IsEqualTo(((M365BrokerFailure?)null, (M365InstallKind?)M365InstallKind.Installed));
        await Assert.That(rejections).IsEqualTo(failure == "signature" ? 1 : 0);
        await Assert.That((await File.ReadAllBytesAsync(provisioner.FinalPath, ct))
            .SequenceEqual(SyntheticMsalPackage.DefaultImage())).IsTrue();

        AuthenticodeVerifier.Outcome Reject()
        {
            rejections++;
            return new AuthenticodeVerifier.Outcome(false, false, "policy refused test signature");
        }
    }

    private static Exception LoadFailure(string failure) => failure switch
    {
        "path" => new InvalidOperationException("MSALRuntime path rejected: native file is outside the native directory"),
        "acl" => new UnauthorizedAccessException("MSALRuntime path rejected: could not open component"),
        "load" => new InvalidOperationException("MSALRuntime load failed"),
        _ => throw new ArgumentOutOfRangeException(nameof(failure)),
    };

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        while (!condition())
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    private sealed class InstallFixture : IAsyncDisposable
    {
        private readonly NuGetMockFixture mock = new();
        private readonly (byte[] Package, MsalRuntimePins.Entry Pin, string Hash) package = SyntheticMsalPackage.Create();
        private readonly string directory = WindowsTestDirectory.New();
        private ServiceProvider clients = null!;

        internal string Directory => directory;

        internal async Task StartAsync(CancellationToken ct)
        {
            string path = Path.Combine(mock.Home, "synthetic.nupkg");
            await File.WriteAllBytesAsync(path, package.Package, ct);
            await mock.StartAsync(new MockUpstreamOptions
            {
                Port = 0,
                ScenariosDirectory = HostFixture.ScenariosDirectory(),
                NuGetPackagePath = path,
            }, ct: ct);
            var services = new ServiceCollection();
            CopilotHttpClientSetup.AddUpstreamClients(services, null, null, OutboundGuard.Configure, null);
            clients = services.BuildServiceProvider();
        }

        internal MsalRuntimeProvisioner Create(
            Func<string, nint, AuthenticodeVerifier.RevocationMode, bool, AuthenticodeVerifier.Outcome> verifier,
            Func<string, MsalRuntimePins.Entry, MsalRuntimeModule>? loaderFactory = null) =>
            new(directory, () => clients.GetRequiredService<MsalRuntimeHttpClient>()(), TimeProvider.System,
                pin: package.Pin,
                revocation: AuthenticodeVerifier.RevocationMode.Online,
                primaryFeed: new Uri(mock.FeedUrl(false)),
                fallbackFeed: new Uri(mock.FeedUrl(true)),
                packageSha256: package.Hash,
                verifier: verifier,
                loaderFactory: loaderFactory
                    ?? ((path, _) => new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version)));

        public async ValueTask DisposeAsync()
        {
            clients?.Dispose();
            await mock.DisposeAsync();
            WindowsTestDirectory.Delete(directory);
        }
    }
}
