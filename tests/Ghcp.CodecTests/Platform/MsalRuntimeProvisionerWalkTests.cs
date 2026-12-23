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

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ExistingNativeDirectoryIsVerifiedAndSecuredBeforeStaging(bool junction, CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        string target = Path.Combine(appDirectory, "target");
        string native = Path.Combine(appDirectory, "native");
        try
        {
            if (junction)
            {
                Directory.CreateDirectory(target);
                MsalRuntimeTestSupport.CreateJunction(native, target);
            }
            else
            {
                Directory.CreateDirectory(native);
                new DirectoryInfo(native).SetAccessControl(PermissiveNativeDescriptor());
            }

            int clients = 0;
            byte[] package = await File.ReadAllBytesAsync(MsalRuntimeTestSupport.CachedPackage(), ct);
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () =>
                {
                    clients++;
                    return new HttpClient(new PackageHandler(package));
                },
                TimeProvider.System,
                abi: new LoaderTestAbi { FakeLoadLibrary = true },
                pin: MsalRuntimePins.X64,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: LoopbackFeed,
                fallbackFeed: LoopbackFeed,
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null));

            M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(null, ct);

            if (junction)
            {
                // The already-existing `native` is never adopted on the strength of its existence.
                await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
                await Assert.That(result.Failure?.Cause).Contains("reparse point");
                await Assert.That(clients).IsEqualTo(0);
                await Assert.That(File.Exists(provisioner.FinalPath)).IsFalse();
            }
            else
            {
                // A directory that existed with a looser descriptor is re-verified and repaired first.
                await Assert.That(result.Value?.Kind).IsEqualTo(M365InstallKind.Installed);
                await Assert.That(MsalRuntimeTestSupport.IsProtectedUserSystemDacl(native)).IsTrue();
                await Assert.That(clients).IsEqualTo(1);
                await Assert.That(File.Exists(provisioner.FinalPath)).IsTrue();
            }
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteJunctionOrDirectory(native);
            MsalRuntimeTestSupport.DeleteJunctionOrDirectory(target);
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    private static readonly Uri LoopbackFeed = new("http://127.0.0.1:1/package");

    [Test, RunOn(OS.Windows), NotInParallel, Timeout(10_000)]
    public async Task AppDirectoryHoldNeverRequestsWriteDacWhileNativeComponentsDo(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            byte[] package = await File.ReadAllBytesAsync(MsalRuntimeTestSupport.CachedPackage(), ct);
            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => new HttpClient(new PackageHandler(package)),
                TimeProvider.System,
                abi: abi,
                pin: MsalRuntimePins.X64,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                primaryFeed: LoopbackFeed,
                fallbackFeed: LoopbackFeed,
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null));

            M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(null, ct);

            await Assert.That(result.Value?.Kind).IsEqualTo(M365InstallKind.Installed);
            const uint ListDirectory = 0x00000001;
            const uint WriteDac = 0x00040000;
            const uint NoDeleteShare = 0x00000003;
            (string Path, uint Access)[] holds = abi.Opens
                .Where(open => (open.Access & ListDirectory) != 0 && open.Share == NoDeleteShare)
                .Select(open => (open.Path, open.Access))
                .ToArray();
            string app = Path.GetFullPath(appDirectory);
            string native = Path.Combine(app, "native");
            string[] nativeHolds =
            [
                native,
                Path.Combine(native, "msalruntime"),
                Path.Combine(native, "msalruntime", MsalRuntimePins.Version),
                Path.GetDirectoryName(provisioner.FinalPath)!,
            ];

            // `appDirectory` is verified through its descriptors and never DACL-repaired, so holding it
            // must not demand a right the install never uses.
            await Assert.That(holds.Any(hold => hold.Path == app)).IsTrue();
            await Assert.That(holds.Where(hold => hold.Path == app).Any(hold => (hold.Access & WriteDac) != 0))
                .IsFalse();
            // Every native component is repaired, so each held handle requested the repair right.
            await Assert.That(nativeHolds.All(path =>
                holds.Any(hold => hold.Path == path && (hold.Access & WriteDac) != 0))).IsTrue();
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task FailedNativeDirectorySetupClosesEveryHeldDirectoryHandle(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            var abi = new LoaderTestAbi { FakeLoadLibrary = true, FailNativeDirectoryHold = true };
            using var provisioner = new MsalRuntimeProvisioner(
                appDirectory,
                () => throw new InvalidOperationException("no client expected"),
                TimeProvider.System,
                abi: abi,
                pin: MsalRuntimePins.X64,
                revocation: AuthenticodeVerifier.RevocationMode.None,
                verifier: (_, _, _, _) => new AuthenticodeVerifier.Outcome(true, false, null));

            M365BrokerResult<M365BackendInstallState> result = await provisioner.InstallAsync(null, ct);

            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(result.Failure?.Cause).Contains("directory handle failed");
            // The app directory was already held when the native component failed: it is closed too.
            await Assert.That(abi.LiveDirectoryHandles).IsEqualTo(0);
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    private static DirectorySecurity PermissiveNativeDescriptor()
    {
        var security = new DirectorySecurity();
        // Keep the current user as owner explicitly: on an elevated Windows CI runner (BUILTIN\Administrators),
        // Directory.CreateDirectory defaults owner to Administrators unless explicitly set to the user SID,
        // which CheckNativeDirectoryOwner rejects before DACL repair runs.
        security.SetOwner(new SecurityIdentifier(MsalRuntimePathSecurity.CurrentUserSid()));
        security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier("S-1-5-11"), FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
            AccessControlType.Allow));
        return security;
    }

    private sealed class PackageHandler(byte[] package) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(package),
            });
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
