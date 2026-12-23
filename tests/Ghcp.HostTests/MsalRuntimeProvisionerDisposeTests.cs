using System.Reflection;
using System.Runtime.Versioning;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;

namespace Ghcp.HostTests;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeProvisionerDisposeTests
{
    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task DisposeDuringActiveLoadDefersOwnedLoaderDisposal(CancellationToken ct)
    {
        (_, MsalRuntimePins.Entry pin, _) = SyntheticMsalPackage.Create();
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => throw new InvalidOperationException("no client expected"),
                TimeProvider.System,
                pin: pin,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                verifier: (_, _, _, _) =>
                {
                    entered.Set();
                    release.Wait(ct);
                    return new AuthenticodeVerifier.Outcome(true, false, null);
                });
            WindowsTestDirectory.CreateProtectedTree(
                appDirectory,
                Path.GetRelativePath(appDirectory, Path.GetDirectoryName(provisioner.FinalPath)!));
            await File.WriteAllBytesAsync(provisioner.FinalPath, SyntheticMsalPackage.DefaultImage(), ct);
            FieldInfo loaderField = typeof(MsalRuntimeProvisioner).GetField(
                "ownedLoader", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Task<M365BrokerResult<MsalRuntimeModule>> pending =
                Task.Run(async () => await provisioner.AcquireModuleAsync(ct), ct);
            await Task.Run(() => entered.Wait(ct), ct);

            provisioner.Dispose();

            try
            {
                await Assert.That(loaderField.GetValue(provisioner)).IsNotNull();
                await Assert.That(pending.IsCompleted).IsFalse();
                release.Set();
                M365BrokerResult<MsalRuntimeModule> result = await pending.WaitAsync(ct);
                await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
                await Assert.That(loaderField.GetValue(provisioner)).IsNull();
                await Assert.That(provisioner.GetInstallState().Kind).IsNotEqualTo(M365InstallKind.Installed);
            }
            finally
            {
                release.Set();
            }
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task DisposeDuringFactoryLoadDiscardsModuleWithoutCaching(CancellationToken ct)
    {
        (_, MsalRuntimePins.Entry pin, _) = SyntheticMsalPackage.Create();
        string appDirectory = WindowsTestDirectory.New();
        try
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => throw new InvalidOperationException("no client expected"),
                TimeProvider.System,
                pin: pin,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null),
                loaderFactory: (path, _) =>
                {
                    entered.Set();
                    release.Wait(ct);
                    return new MsalRuntimeModule(0x9001, path, MsalRuntimePins.Version);
                });
            WindowsTestDirectory.CreateProtectedTree(
                appDirectory,
                Path.GetRelativePath(appDirectory, Path.GetDirectoryName(provisioner.FinalPath)!));
            await File.WriteAllBytesAsync(provisioner.FinalPath, SyntheticMsalPackage.DefaultImage(), ct);
            Task<M365BrokerResult<MsalRuntimeModule>> pending =
                Task.Run(async () => await provisioner.AcquireModuleAsync(ct), ct);
            await Task.Run(() => entered.Wait(ct), ct);

            provisioner.Dispose();
            release.Set();
            M365BrokerResult<MsalRuntimeModule> result = await pending.WaitAsync(ct);

            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(result.Failure?.Cause).Contains("disposed");
            await Assert.That(provisioner.GetInstallState().Kind).IsEqualTo(M365InstallKind.NotInstalled);
        }
        finally
        {
            WindowsTestDirectory.Delete(appDirectory);
        }
    }
}
