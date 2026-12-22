using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeProvisionerWalkTests
{
    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task VolumeRootRejectionPrecedesDirectoryMutationAndStaleCleanup(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string finalDirectory = Path.Combine(
                appDirectory, "native", "msalruntime", MsalRuntimePins.Version, MsalRuntimePins.X64.Rid);
            MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            string stale = Path.Combine(finalDirectory, ".tmp-stale");
            await File.WriteAllBytesAsync(stale, [1, 2, 3], ct);
            File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-2));
            string root = Path.GetPathRoot(appDirectory)!;
            var abi = new VolumeRootAbi(root);
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => throw new InvalidOperationException("no client expected"),
                TimeProvider.System,
                abi: abi);

            M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(null, ct);

            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(result.Failure?.Cause).Contains("ancestor " + root);
            await Assert.That(result.Failure?.Cause).Contains("ace-dangerous-rights");
            await Assert.That(File.Exists(stale)).IsTrue();
            await Assert.That(abi.Opens.Any(open =>
                string.Equals(open.Path, root, StringComparison.OrdinalIgnoreCase)
                && open.Access == 0x00020080u
                && open.Share == 0x00000007u)).IsTrue();
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task UnsafeInheritedDaclOnANewlyCreatedAncestorAbortsBeforeTheNativeTree(CancellationToken ct)
    {
        string parent = MsalRuntimeTestSupport.NewAppDirectory();
        string created = Path.Combine(parent, "created");
        string appDirectory = Path.Combine(created, "app");
        try
        {
            var abi = new InheritedAclAbi(created);
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => throw new InvalidOperationException("no client expected"),
                TimeProvider.System,
                abi: abi);

            M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(null, ct);

            // The first walk could not see `created`; the re-walk after creation must refuse the ACE the
            // new directory inherited, before `native` or a staged download exists below it.
            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(result.Failure?.Cause).Contains("ace-dangerous-rights");
            await Assert.That(result.Failure?.Cause).Contains(created);
            await Assert.That(abi.Inspected).IsTrue();
            await Assert.That(Directory.Exists(Path.Combine(appDirectory, "native"))).IsFalse();
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(parent);
        }
    }

    private sealed class InheritedAclAbi(string created) : MsalRuntimeAbi
    {
        private readonly Dictionary<nint, string> opened = [];

        internal bool Inspected { get; private set; }

        internal override nint CreateFileW(
            string path, uint access, uint share, nint securityAttributes, uint disposition, uint flags,
            nint template)
        {
            nint handle = MsalRuntimeNative.Instance.CreateFileW(
                path, access, share, securityAttributes, disposition, flags, template);
            if (handle is not 0 and not -1)
            {
                opened[handle] = path;
            }

            return handle;
        }

        internal override bool GetFileInformationByHandle(nint handle, out ByHandleFileInfo information) =>
            MsalRuntimeNative.Instance.GetFileInformationByHandle(handle, out information);

        internal override RawSecurityDescriptor? GetHandleSecurity(nint handle)
        {
            if (opened.TryGetValue(handle, out string? path)
                && string.Equals(path, created, StringComparison.OrdinalIgnoreCase))
            {
                Inspected = true;
                string user = MsalRuntimePathSecurity.CurrentUserSid();
                return new RawSecurityDescriptor($"O:{user}G:{user}D:AI(A;OICI;FA;;;WD)");
            }

            return MsalRuntimeNative.Instance.GetHandleSecurity(handle);
        }

        internal override bool CloseHandle(nint handle)
        {
            opened.Remove(handle);
            return MsalRuntimeNative.Instance.CloseHandle(handle);
        }

        internal override uint GetDriveTypeW(string root) => MsalRuntimeNative.Instance.GetDriveTypeW(root);

        internal override unsafe bool GetVolumeInformationByHandleW(
            nint handle, char* volumeName, uint volumeNameSize, out uint serialNumber, out uint maxComponentLength,
            out uint fileSystemFlags, char* fileSystemName, uint fileSystemNameSize) =>
            MsalRuntimeNative.Instance.GetVolumeInformationByHandleW(
                handle, volumeName, volumeNameSize, out serialNumber, out maxComponentLength, out fileSystemFlags,
                fileSystemName, fileSystemNameSize);
    }

    private sealed class VolumeRootAbi(string root) : MsalRuntimeAbi
    {
        private nint volumeRootHandle;

        internal string Root { get; } = root;

        internal List<(string Path, uint Access, uint Share)> Opens { get; } = [];

        internal override nint CreateFileW(
            string path, uint access, uint share, nint securityAttributes, uint disposition, uint flags, nint template)
        {
            nint handle = MsalRuntimeNative.Instance.CreateFileW(
                path, access, share, securityAttributes, disposition, flags, template);
            if (handle is not 0 and not -1 && string.Equals(path, Root, StringComparison.OrdinalIgnoreCase))
            {
                Opens.Add((path, access, share));
                volumeRootHandle = handle;
            }

            return handle;
        }

        internal override bool GetFileInformationByHandle(nint handle, out ByHandleFileInfo information) =>
            MsalRuntimeNative.Instance.GetFileInformationByHandle(handle, out information);

        internal override RawSecurityDescriptor? GetHandleSecurity(nint handle) =>
            handle != 0 && handle == volumeRootHandle
                ? new RawSecurityDescriptor("O:SYG:SYD:PAI(A;OICI;FA;;;SY)(A;;0x001301BF;;;AU)")
                : MsalRuntimeNative.Instance.GetHandleSecurity(handle);

        internal override bool CloseHandle(nint handle) => MsalRuntimeNative.Instance.CloseHandle(handle);

        internal override uint GetDriveTypeW(string rootPath) =>
            MsalRuntimeNative.Instance.GetDriveTypeW(rootPath);

        internal override unsafe bool GetVolumeInformationByHandleW(
            nint handle, char* volumeName, uint volumeNameSize, out uint serialNumber, out uint maxComponentLength,
            out uint fileSystemFlags, char* fileSystemName, uint fileSystemNameSize) =>
            MsalRuntimeNative.Instance.GetVolumeInformationByHandleW(
                handle, volumeName, volumeNameSize, out serialNumber, out maxComponentLength, out fileSystemFlags,
                fileSystemName, fileSystemNameSize);
    }
}
