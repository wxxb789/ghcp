using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Platform;
using Ghcp.Platform.Linux;
using Ghcp.Platform.MacOs;
using Ghcp.Platform.Unix;
using Ghcp.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests.Platform;

public sealed partial class PlatformSeamTests
{
    [Test]
    public async Task AppDataLocationsResolvePerOsAndHonorAbsoluteOverrideOnly()
    {
        var linuxDefaultEnv = new FakePlatformEnvironment(home: "/home/alice");
        await Assert.That(new LinuxAppDataLocation(linuxDefaultEnv).GetAppDirectory())
            .IsEqualTo(Path.Combine("/home/alice", ".local", "share", "ghcp"));
        await Assert.That(new LinuxAppDataLocation(linuxDefaultEnv).GetGhcProxyDirectory())
            .IsEqualTo(Path.Combine("/home/alice", ".local", "share", "ghc-proxy"));

        var linuxXdgEnv = new FakePlatformEnvironment(home: "/home/alice", vars: new() { ["XDG_DATA_HOME"] = "/var/data" });
        await Assert.That(new LinuxAppDataLocation(linuxXdgEnv).GetAppDirectory())
            .IsEqualTo(Path.Combine("/var/data", "ghcp"));

        var linuxRelativeXdg = new FakePlatformEnvironment(home: "/home/alice", vars: new() { ["XDG_DATA_HOME"] = "relative/path" });
        await Assert.That(new LinuxAppDataLocation(linuxRelativeXdg).GetAppDirectory())
            .IsEqualTo(Path.Combine("/home/alice", ".local", "share", "ghcp"));

        var linuxEmptyXdg = new FakePlatformEnvironment(home: "/home/alice", vars: new() { ["XDG_DATA_HOME"] = "   " });
        await Assert.That(new LinuxAppDataLocation(linuxEmptyXdg).GetAppDirectory())
            .IsEqualTo(Path.Combine("/home/alice", ".local", "share", "ghcp"));

        var macEnv = new FakePlatformEnvironment(home: "/Users/alice");
        await Assert.That(new MacOsAppDataLocation(macEnv).GetAppDirectory())
            .IsEqualTo(Path.Combine("/Users/alice", "Library", "Application Support", "ghcp"));
        await Assert.That(new MacOsAppDataLocation(macEnv).GetGhcProxyDirectory())
            .IsEqualTo(Path.Combine("/Users/alice", ".local", "share", "ghc-proxy"));

        var winEnv = new FakePlatformEnvironment(home: @"C:\Users\alice", localAppData: @"C:\Users\alice\AppData\Local");
        await Assert.That(new WindowsAppDataLocation(winEnv).GetAppDirectory())
            .IsEqualTo(Path.Combine(@"C:\Users\alice\AppData\Local", "ghcp"));
        await Assert.That(new WindowsAppDataLocation(winEnv).GetGhcProxyDirectory())
            .IsEqualTo(Path.Combine(@"C:\Users\alice", ".local", "share", "ghc-proxy"));

        string absoluteOverride = OperatingSystem.IsWindows() ? @"C:\ghcp-override" : "/tmp/ghcp-override";
        var overrideEnv = new FakePlatformEnvironment(home: "/home/alice", vars: new() { ["GHCP_HOME"] = absoluteOverride });
        await Assert.That(new LinuxAppDataLocation(overrideEnv).GetAppDirectory()).IsEqualTo(absoluteOverride);
        await Assert.That(new MacOsAppDataLocation(overrideEnv).GetAppDirectory()).IsEqualTo(absoluteOverride);
        await Assert.That(new WindowsAppDataLocation(overrideEnv).GetAppDirectory()).IsEqualTo(absoluteOverride);

        var relativeOverrideEnv = new FakePlatformEnvironment(home: "/home/alice", vars: new() { ["GHCP_HOME"] = "relative/ghcp" });
        await Assert.That(() => new LinuxAppDataLocation(relativeOverrideEnv).GetAppDirectory()).Throws<AppDataLocationException>();
        await Assert.That(() => new MacOsAppDataLocation(relativeOverrideEnv).GetAppDirectory()).Throws<AppDataLocationException>();
        await Assert.That(() => new WindowsAppDataLocation(relativeOverrideEnv).GetAppDirectory()).Throws<AppDataLocationException>();
    }

    [Test]
    public async Task OpenUrlStartInfoAndSchemeValidationWorkOnEveryOs()
    {
        Uri https = new("https://github.com/login/device");
        Uri loopbackHttp = new("http://127.0.0.1:4141/login/device");

        ProcessStartInfo winInfo = WindowsExternalProcessLauncher.BuildOpenUrlStartInfo(https);
        await Assert.That(winInfo.UseShellExecute).IsTrue();
        await Assert.That(winInfo.FileName).IsEqualTo(https.AbsoluteUri);

        ProcessStartInfo macInfo = MacOsExternalProcessLauncher.BuildOpenUrlStartInfo(loopbackHttp);
        await Assert.That(macInfo.UseShellExecute).IsFalse();
        await Assert.That(macInfo.FileName).IsEqualTo("open");
        await Assert.That(macInfo.ArgumentList.Count).IsEqualTo(1);
        await Assert.That(macInfo.ArgumentList[0]).IsEqualTo(loopbackHttp.AbsoluteUri);

        ProcessStartInfo linuxInfo = LinuxExternalProcessLauncher.BuildOpenUrlStartInfo(https);
        await Assert.That(linuxInfo.UseShellExecute).IsFalse();
        await Assert.That(linuxInfo.FileName).IsEqualTo("xdg-open");
        await Assert.That(linuxInfo.ArgumentList.Count).IsEqualTo(1);
        await Assert.That(linuxInfo.ArgumentList[0]).IsEqualTo(https.AbsoluteUri);

        await Assert.That(() => OpenUrlValidation.Validate(new Uri("file:///etc/passwd"))).Throws<ArgumentException>();
        await Assert.That(() => OpenUrlValidation.Validate(new Uri("javascript:alert(1)"))).Throws<ArgumentException>();
        await Assert.That(() => OpenUrlValidation.Validate(new Uri("http://example.com/login"))).Throws<ArgumentException>();
    }

    [Test]
    public async Task RegistrationSelectsCurrentOperatingSystemImplementations()
    {
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services, new FakePlatformEnvironment(home: Path.GetTempPath()), TimeProvider.System);
        await using ServiceProvider provider = services.BuildServiceProvider();

        IAppDataLocation location = provider.GetRequiredService<IAppDataLocation>();
        ICredentialProtector protector = provider.GetRequiredService<ICredentialProtector>();
        IOwnerOnlyFileStore fileStore = provider.GetRequiredService<IOwnerOnlyFileStore>();
        IExternalProcessLauncher launcher = provider.GetRequiredService<IExternalProcessLauncher>();

        if (OperatingSystem.IsWindows())
        {
            await Assert.That(location).IsTypeOf<WindowsAppDataLocation>();
            await Assert.That(protector).IsTypeOf<WindowsCredentialProtector>();
            await Assert.That(fileStore).IsTypeOf<WindowsOwnerOnlyFileStore>();
            await Assert.That(launcher).IsTypeOf<WindowsExternalProcessLauncher>();
        }
        else if (OperatingSystem.IsMacOS())
        {
            await Assert.That(location).IsTypeOf<MacOsAppDataLocation>();
            await Assert.That(protector).IsTypeOf<UnixCredentialProtector>();
            await Assert.That(fileStore).IsTypeOf<UnixOwnerOnlyFileStore>();
            await Assert.That(launcher).IsTypeOf<MacOsExternalProcessLauncher>();
        }
        else
        {
            await Assert.That(location).IsTypeOf<LinuxAppDataLocation>();
            await Assert.That(protector).IsTypeOf<UnixCredentialProtector>();
            await Assert.That(fileStore).IsTypeOf<UnixOwnerOnlyFileStore>();
            await Assert.That(launcher).IsTypeOf<LinuxExternalProcessLauncher>();
        }
    }

    [Test]
    public async Task CredentialProtectorEnforcesCurrentOsContract()
    {
        string canonical = GitHubTokenCodec.EncodeCanonical("ghu_FAKE_platform_0001");

        if (OperatingSystem.IsWindows())
        {
            var protector = new WindowsCredentialProtector();
            string envelope = protector.Protect(canonical, "work");
            await Assert.That(envelope.StartsWith(WindowsCredentialProtector.DpapiPrefix, StringComparison.Ordinal)).IsTrue();
            await Assert.That(envelope).IsNotEqualTo(canonical);

            string unwrapped = protector.Unprotect(envelope, "work", "C:\\tmp\\credentials.json");
            await Assert.That(unwrapped).IsEqualTo(canonical);

            string plainAccepted = protector.Unprotect(canonical, "work", "C:\\tmp\\credentials.json");
            await Assert.That(plainAccepted).IsEqualTo(canonical);

            string dir = NewTempDirectory();
            try
            {
                string path = GitHubTokenStore.CredentialsPath(dir);
                string plainStoreJson =
                    "{\n  \"version\": 1,\n  \"activeAccount\": \"first\",\n  \"accounts\": {\n    \"first\": {\n      \"githubToken\": \""
                    + canonical
                    + "\"\n    }\n  }\n}\n";
                await File.WriteAllTextAsync(path, plainStoreJson);

                var store = new GitHubTokenStore(new WindowsOwnerOnlyFileStore(TimeProvider.System), protector);
                GitHubCredentialSnapshot? before = await store.ReadAsync(path, onRepairWarning: null, CancellationToken.None);
                await Assert.That(before!.Accounts["first"].GitHubToken).IsEqualTo("ghu_FAKE_platform_0001");

                await store.SaveAccountAsync(path, "second", "ghu_FAKE_platform_0002", gheDomain: null, onRepairWarning: null, CancellationToken.None);
                string rawAfter = await File.ReadAllTextAsync(path);
                await Assert.That(rawAfter.Contains(canonical, StringComparison.Ordinal)).IsFalse();
                await Assert.That(rawAfter.Split(WindowsCredentialProtector.DpapiPrefix).Length - 1).IsEqualTo(2);
            }
            finally
            {
                DeleteDirectory(dir);
            }

            string tampered = WindowsCredentialProtector.DpapiPrefix + "AAAA";
            CredentialProtectionException? caught = null;
            try
            {
                protector.Unprotect(tampered, "tampered-acct", "C:\\tmp\\credentials.json");
            }
            catch (CredentialProtectionException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught!.Message.Contains("tampered-acct", StringComparison.Ordinal)).IsTrue();
        }
        else
        {
            var protector = new UnixCredentialProtector();
            string stored = protector.Protect(canonical, "work");
            await Assert.That(stored).IsEqualTo(canonical);
            await Assert.That(protector.Unprotect(stored, "work", "/tmp/credentials.json")).IsEqualTo(canonical);

            CredentialProtectionException? caught = null;
            try
            {
                protector.Unprotect("dpapi:v1:AAAA", "win-acct", "/tmp/credentials.json");
            }
            catch (CredentialProtectionException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught!.Message.Contains("win-acct", StringComparison.Ordinal)).IsTrue();
        }
    }

    [Test]
    public async Task ProcessPlatformEnvironmentIsNonInteractiveOnlyWhenInputAndErrorAreRedirected()
    {
        await Assert.That(ProcessPlatformEnvironment.IsInteractive(isInputRedirected: false, isErrorRedirected: false)).IsTrue();
        await Assert.That(ProcessPlatformEnvironment.IsInteractive(isInputRedirected: true, isErrorRedirected: false)).IsTrue();
        await Assert.That(ProcessPlatformEnvironment.IsInteractive(isInputRedirected: false, isErrorRedirected: true)).IsTrue();
        await Assert.That(ProcessPlatformEnvironment.IsInteractive(isInputRedirected: true, isErrorRedirected: true)).IsFalse();

        await Assert.That(new ProcessPlatformEnvironment(() => false, () => false).IsInteractiveTerminal).IsTrue();
        await Assert.That(new ProcessPlatformEnvironment(() => true, () => false).IsInteractiveTerminal).IsTrue();
        await Assert.That(new ProcessPlatformEnvironment(() => false, () => true).IsInteractiveTerminal).IsTrue();
        await Assert.That(new ProcessPlatformEnvironment(() => true, () => true).IsInteractiveTerminal).IsFalse();
        await Assert.That(ProcessPlatformEnvironment.Instance.IsInteractiveTerminal)
            .IsEqualTo(ProcessPlatformEnvironment.IsInteractive(Console.IsInputRedirected, Console.IsErrorRedirected));
    }

    [Test, NotInParallel]
    public async Task OwnerOnlyFileStoreEnforcesAndRepairsCurrentOsPermissions()
    {
        string root = NewTempDirectory();
        string appDir = Path.Combine(root, "app");
        string filePath = Path.Combine(appDir, "credentials.json");

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var store = new WindowsOwnerOnlyFileStore(TimeProvider.System);
                byte[] payload = Encoding.UTF8.GetBytes("{\"ok\":true}\n");
                await store.WriteAtomicallyAsync(filePath, (s, ct) => s.WriteAsync(payload, ct).AsTask(), CancellationToken.None);

                DirectorySecurity dirSecurity = new DirectoryInfo(appDir).GetAccessControl();
                await Assert.That(dirSecurity.AreAccessRulesProtected).IsTrue();
                await Assert.That(HasOnlyCurrentUserAndSystem(dirSecurity)).IsTrue();

                FileSecurity fileSecurity = new FileInfo(filePath).GetAccessControl();
                await Assert.That(fileSecurity.AreAccessRulesProtected).IsTrue();
                await Assert.That(HasOnlyCurrentUserAndSystem(fileSecurity)).IsTrue();

                // The store must accept the DACL it wrote itself without a repair warning.
                var cleanWarnings = new List<string>();
                byte[]? cleanRead = await store.ReadAllBytesAsync(filePath, cleanWarnings.Add, CancellationToken.None);
                await Assert.That(cleanRead!.AsSpan().SequenceEqual(payload)).IsTrue();
                await Assert.That(cleanWarnings.Count).IsEqualTo(0);

                var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
                dirSecurity.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
                dirSecurity.AddAccessRule(new FileSystemAccessRule(
                    everyone,
                    FileSystemRights.Read,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                new DirectoryInfo(appDir).SetAccessControl(dirSecurity);

                fileSecurity.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
                fileSecurity.AddAccessRule(new FileSystemAccessRule(everyone, FileSystemRights.Read, AccessControlType.Allow));
                new FileInfo(filePath).SetAccessControl(fileSecurity);

                var warnings = new List<string>();
                byte[]? readBack = await store.ReadAllBytesAsync(filePath, warnings.Add, CancellationToken.None);
                await Assert.That(readBack!.AsSpan().SequenceEqual(payload)).IsTrue();
                await Assert.That(warnings.Count).IsEqualTo(2);
                await Assert.That(warnings.Any(w => w.Contains(appDir, StringComparison.Ordinal) && !w.Contains(filePath, StringComparison.Ordinal))).IsTrue();
                await Assert.That(warnings.Any(w => w.Contains(filePath, StringComparison.Ordinal))).IsTrue();

                DirectorySecurity repairedDirSecurity = new DirectoryInfo(appDir).GetAccessControl();
                await Assert.That(repairedDirSecurity.AreAccessRulesProtected).IsTrue();
                await Assert.That(HasOnlyCurrentUserAndSystem(repairedDirSecurity)).IsTrue();

                FileSecurity repairedSecurity = new FileInfo(filePath).GetAccessControl();
                await Assert.That(repairedSecurity.AreAccessRulesProtected).IsTrue();
                await Assert.That(HasOnlyCurrentUserAndSystem(repairedSecurity)).IsTrue();

                using WindowsIdentity identity = WindowsIdentity.GetCurrent();
                SecurityIdentifier currentUser = identity.User!;
                var userOnlyDir = new DirectorySecurity();
                userOnlyDir.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                userOnlyDir.AddAccessRule(new FileSystemAccessRule(
                    currentUser,
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                new DirectoryInfo(appDir).SetAccessControl(userOnlyDir);

                var userOnlyFile = new FileSecurity();
                userOnlyFile.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                userOnlyFile.AddAccessRule(new FileSystemAccessRule(
                    currentUser,
                    FileSystemRights.FullControl,
                    AccessControlType.Allow));
                new FileInfo(filePath).SetAccessControl(userOnlyFile);

                var missingSystemWarnings = new List<string>();
                byte[]? missingSystemRead = await store.ReadAllBytesAsync(filePath, missingSystemWarnings.Add, CancellationToken.None);
                await Assert.That(missingSystemRead!.AsSpan().SequenceEqual(payload)).IsTrue();
                await Assert.That(missingSystemWarnings.Count).IsEqualTo(2);
                await Assert.That(HasOnlyCurrentUserAndSystem(new DirectoryInfo(appDir).GetAccessControl())).IsTrue();
                await Assert.That(HasOnlyCurrentUserAndSystem(new FileInfo(filePath).GetAccessControl())).IsTrue();
            }
            else
            {
                var store = new UnixOwnerOnlyFileStore();
                byte[] payload = Encoding.UTF8.GetBytes("{\"ok\":true}\n");
                UnixFileMode? observedDirModeAtCreate = null;
                UnixFileMode? observedTempModeAtCreate = null;
                string? observedTempPath = null;

                await store.WriteAtomicallyAsync(
                    filePath,
                    async (s, ct) =>
                    {
                        if (!OperatingSystem.IsWindows())
                        {
                            var fs = (FileStream)s;
                            observedTempPath = fs.Name;
                            observedDirModeAtCreate = File.GetUnixFileMode(appDir);
                            observedTempModeAtCreate = File.GetUnixFileMode(fs.Name);
                        }

                        await s.WriteAsync(payload, ct);
                    },
                    CancellationToken.None);

                // Modes must already be owner-only at creation time (before rename, no post-create chmod).
                await Assert.That(observedTempPath).IsNotNull();
                await Assert.That(Path.GetFullPath(observedTempPath!)).IsNotEqualTo(Path.GetFullPath(filePath));
                await Assert.That(observedDirModeAtCreate).IsEqualTo(UnixOwnerOnlyFileStore.DirectoryMode);
                await Assert.That(observedTempModeAtCreate).IsEqualTo(UnixOwnerOnlyFileStore.FileMode);

                await Assert.That(File.GetUnixFileMode(appDir)).IsEqualTo(UnixOwnerOnlyFileStore.DirectoryMode);
                await Assert.That(File.GetUnixFileMode(filePath)).IsEqualTo(UnixOwnerOnlyFileStore.FileMode);

                UnixFileMode wideDir = UnixOwnerOnlyFileStore.DirectoryMode
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
                UnixFileMode wideFile = UnixOwnerOnlyFileStore.FileMode
                    | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
                File.SetUnixFileMode(appDir, wideDir);
                File.SetUnixFileMode(filePath, wideFile);

                var warnings = new List<string>();
                byte[]? readBack = await store.ReadAllBytesAsync(filePath, warnings.Add, CancellationToken.None);
                await Assert.That(readBack!.AsSpan().SequenceEqual(payload)).IsTrue();
                await Assert.That(warnings.Count).IsEqualTo(2);
                string directoryWarning = warnings.Single(w => w.Contains(appDir, StringComparison.Ordinal) && !w.Contains(filePath, StringComparison.Ordinal));
                string fileWarning = warnings.Single(w => w.Contains(filePath, StringComparison.Ordinal));
                await Assert.That(directoryWarning)
                    .IsEqualTo($"Repaired overly permissive directory permissions on {appDir} (set mode 0700).");
                await Assert.That(fileWarning)
                    .IsEqualTo($"Repaired overly permissive file permissions on {filePath} (set mode 0600).");
                await Assert.That(File.GetUnixFileMode(appDir)).IsEqualTo(UnixOwnerOnlyFileStore.DirectoryMode);
                await Assert.That(File.GetUnixFileMode(filePath)).IsEqualTo(UnixOwnerOnlyFileStore.FileMode);

                UnixFileMode missingOwnerDir = UnixFileMode.UserRead | UnixFileMode.UserExecute;
                UnixFileMode missingOwnerFile = UnixFileMode.UserRead;
                File.SetUnixFileMode(appDir, missingOwnerDir);
                File.SetUnixFileMode(filePath, missingOwnerFile);

                var missingOwnerWarnings = new List<string>();
                byte[]? missingOwnerRead = await store.ReadAllBytesAsync(filePath, missingOwnerWarnings.Add, CancellationToken.None);
                await Assert.That(missingOwnerRead!.AsSpan().SequenceEqual(payload)).IsTrue();
                await Assert.That(missingOwnerWarnings.Count).IsEqualTo(2);
                string missingOwnerDirWarning = missingOwnerWarnings.Single(
                    w => w.Contains(appDir, StringComparison.Ordinal) && !w.Contains(filePath, StringComparison.Ordinal));
                string missingOwnerFileWarning = missingOwnerWarnings.Single(w => w.Contains(filePath, StringComparison.Ordinal));
                await Assert.That(missingOwnerDirWarning)
                    .IsEqualTo($"Repaired missing owner directory permissions on {appDir} (set mode 0700).");
                await Assert.That(missingOwnerFileWarning)
                    .IsEqualTo($"Repaired missing owner file permissions on {filePath} (set mode 0600).");
                await Assert.That(File.GetUnixFileMode(appDir)).IsEqualTo(UnixOwnerOnlyFileStore.DirectoryMode);
                await Assert.That(File.GetUnixFileMode(filePath)).IsEqualTo(UnixOwnerOnlyFileStore.FileMode);

                UnixFileMode mixedDir = UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupRead;
                UnixFileMode mixedFile = UnixFileMode.UserRead | UnixFileMode.OtherRead;
                File.SetUnixFileMode(appDir, mixedDir);
                File.SetUnixFileMode(filePath, mixedFile);

                var mixedWarnings = new List<string>();
                byte[]? mixedRead = await store.ReadAllBytesAsync(filePath, mixedWarnings.Add, CancellationToken.None);
                await Assert.That(mixedRead!.AsSpan().SequenceEqual(payload)).IsTrue();
                await Assert.That(mixedWarnings.Count).IsEqualTo(2);
                await Assert.That(mixedWarnings.Single(w => w.Contains(appDir, StringComparison.Ordinal) && !w.Contains(filePath, StringComparison.Ordinal)))
                    .IsEqualTo($"Repaired overly permissive and missing owner directory permissions on {appDir} (set mode 0700).");
                await Assert.That(mixedWarnings.Single(w => w.Contains(filePath, StringComparison.Ordinal)))
                    .IsEqualTo($"Repaired overly permissive and missing owner file permissions on {filePath} (set mode 0600).");
                await Assert.That(File.GetUnixFileMode(appDir)).IsEqualTo(UnixOwnerOnlyFileStore.DirectoryMode);
                await Assert.That(File.GetUnixFileMode(filePath)).IsEqualTo(UnixOwnerOnlyFileStore.FileMode);

                if (OperatingSystem.IsLinux())
                {
                    await VerifyCreationModesUnderBothUmaskSettingsAsync(root);
                }
            }
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Test, Timeout(10_000)]
    public async Task OwnerOnlyFileStoreAtomicallyReplacesTargetAndHandlesRenameContention(CancellationToken ct)
    {
        string root = NewTempDirectory();
        string appDir = Path.Combine(root, "app");
        string filePath = Path.Combine(appDir, "credentials.json");

        try
        {
            byte[] initial = Encoding.UTF8.GetBytes("{\"version\":1,\"keep\":\"original\"}\n");
            byte[] updated = Encoding.UTF8.GetBytes("{\"version\":1,\"keep\":\"updated\"}\n");

            if (OperatingSystem.IsWindows())
            {
                var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
                var retry1Scheduled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var retry2Scheduled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                int retryCount = 0;
                var store = new WindowsOwnerOnlyFileStore(clock, attempt =>
                {
                    Interlocked.Increment(ref retryCount);
                    if (attempt == 0)
                    {
                        retry1Scheduled.TrySetResult();
                    }
                    else if (attempt == 1)
                    {
                        retry2Scheduled.TrySetResult();
                    }
                });
                await store.WriteAtomicallyAsync(filePath, (s, c) => s.WriteAsync(initial, c).AsTask(), ct);
                File.SetCreationTimeUtc(filePath, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));

                // Hold an exclusive lock on the target so File.Move hits a sharing violation on attempts 0 and 1
                // (10 ms and 25 ms via FakeTimeProvider), then release before attempt 2 succeeds.
                FileStream locker = new(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                try
                {
                    Task writeTask = store.WriteAtomicallyAsync(filePath, (s, c) => s.WriteAsync(updated, c).AsTask(), ct);
                    await retry1Scheduled.Task.WaitAsync(ct);
                    await Task.Yield();
                    await Assert.That(writeTask.IsCompleted).IsFalse();

                    clock.Advance(TimeSpan.FromMilliseconds(10));
                    await retry2Scheduled.Task.WaitAsync(ct);
                    await Task.Yield();
                    await Assert.That(writeTask.IsCompleted).IsFalse();

                    locker.Dispose();
                    clock.Advance(TimeSpan.FromMilliseconds(25));
                    await writeTask;
                }
                finally
                {
                    locker.Dispose();
                }

                await Assert.That(Volatile.Read(ref retryCount)).IsEqualTo(2);
                // An atomic rename replaces the target with the freshly created temp file (new NTFS file entry),
                // whereas File.Copy(overwrite: true) truncates/overwrites the existing target and preserves its 2000 CreationTimeUtc.
                await Assert.That(File.GetCreationTimeUtc(filePath).Year).IsGreaterThan(2000);
                byte[] after = await File.ReadAllBytesAsync(filePath, ct);
                await Assert.That(after.AsSpan().SequenceEqual(updated)).IsTrue();
                await Assert.That(Directory.GetFiles(appDir, "*.tmp").Length).IsEqualTo(0);
            }
            else
            {
                // Hold an open read handle on the original target: atomic rename unlinks the old directory entry
                // and installs the new inode, so the existing handle continues reading the original bytes while
                // the path yields the new bytes. File.Copy(overwrite: true) would overwrite the same inode in place
                // and corrupt what the open handle sees.
                var store = new UnixOwnerOnlyFileStore();
                await store.WriteAtomicallyAsync(filePath, (s, c) => s.WriteAsync(initial, c).AsTask(), ct);

                using var oldHandle = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                await store.WriteAtomicallyAsync(filePath, (s, c) => s.WriteAsync(updated, c).AsTask(), ct);

                byte[] fromOldInode = new byte[initial.Length];
                int read = await oldHandle.ReadAsync(fromOldInode, ct);
                await Assert.That(read).IsEqualTo(initial.Length);
                await Assert.That(fromOldInode.AsSpan().SequenceEqual(initial)).IsTrue();

                byte[] fromNewPath = await File.ReadAllBytesAsync(filePath, ct);
                await Assert.That(fromNewPath.AsSpan().SequenceEqual(updated)).IsTrue();
                await Assert.That(Directory.GetFiles(appDir, "*.tmp").Length).IsEqualTo(0);
            }
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool HasOnlyCurrentUserAndSystem(FileSystemSecurity security)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier currentUser = identity.User!;
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        AuthorizationRuleCollection rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier));

        bool sawUser = false;
        bool sawSystem = false;
        foreach (AuthorizationRule raw in rules)
        {
            if (raw is not FileSystemAccessRule rule)
            {
                return false;
            }

            if (rule.AccessControlType != AccessControlType.Allow)
            {
                return false;
            }

            if (rule.IdentityReference.Equals(currentUser))
            {
                sawUser = true;
            }
            else if (rule.IdentityReference.Equals(systemSid))
            {
                sawSystem = true;
            }
            else
            {
                return false;
            }
        }

        return sawUser && sawSystem;
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static async Task VerifyCreationModesUnderBothUmaskSettingsAsync(string root)
    {
        const uint Umask077 = 0x3F;
        uint originalUmask = Umask(0);
        try
        {
            await AssertCreatedModesAsync(
                Path.Combine(root, "umask-000"),
                Path.Combine(root, "umask-000", "credentials.json"));

            _ = Umask(Umask077);
            await AssertCreatedModesAsync(
                Path.Combine(root, "umask-077"),
                Path.Combine(root, "umask-077", "credentials.json"));
        }
        finally
        {
            _ = Umask(originalUmask);
        }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static async Task AssertCreatedModesAsync(string appDir, string filePath)
    {
        var store = new UnixOwnerOnlyFileStore();
        UnixFileMode? observedDirMode = null;
        UnixFileMode? observedTempMode = null;

        await store.WriteAtomicallyAsync(
            filePath,
            async (stream, ct) =>
            {
                observedDirMode = File.GetUnixFileMode(appDir);
                observedTempMode = File.GetUnixFileMode(((FileStream)stream).Name);
                await stream.WriteAsync("{}\n"u8.ToArray(), ct);
            },
            CancellationToken.None);

        await Assert.That(observedDirMode).IsEqualTo(UnixOwnerOnlyFileStore.DirectoryMode);
        await Assert.That(observedTempMode).IsEqualTo(UnixOwnerOnlyFileStore.FileMode);
        await Assert.That(File.GetUnixFileMode(filePath)).IsEqualTo(UnixOwnerOnlyFileStore.FileMode);
    }

    [LibraryImport("libc", EntryPoint = "umask")]
    private static partial uint Umask(uint mask);

    private static string NewTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ghcp-platform-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private sealed class FakePlatformEnvironment : IPlatformEnvironment
    {
        private readonly string _home;
        private readonly string _localAppData;
        private readonly Dictionary<string, string> _vars;

        public FakePlatformEnvironment(string home, string localAppData = "", Dictionary<string, string>? vars = null)
        {
            _home = home;
            _localAppData = localAppData;
            _vars = vars ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }

        public string? GetVariable(string name) => _vars.TryGetValue(name, out string? value) ? value : null;

        public string GetHomeDirectory() => _home;

        public string GetLocalAppDataDirectory() => _localAppData;

        public bool IsInteractiveTerminal => false;

        public bool IsStandardOutputTerminal => false;

        public bool IsWindowsHost => false;
    }
}
