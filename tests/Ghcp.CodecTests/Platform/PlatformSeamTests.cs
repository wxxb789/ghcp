using System.Diagnostics;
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

namespace Ghcp.CodecTests.Platform;

public sealed class PlatformSeamTests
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

            // Plain canonical value is accepted on read and re-wrapped on the next write.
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

                // Widen DACL by granting Everyone Read and re-enabling inheritance, then verify read repairs and warns.
                var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
                fileSecurity.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
                fileSecurity.AddAccessRule(new FileSystemAccessRule(everyone, FileSystemRights.Read, AccessControlType.Allow));
                new FileInfo(filePath).SetAccessControl(fileSecurity);

                var warnings = new List<string>();
                byte[]? readBack = await store.ReadAllBytesAsync(filePath, warnings.Add, CancellationToken.None);
                await Assert.That(readBack!.AsSpan().SequenceEqual(payload)).IsTrue();
                await Assert.That(warnings.Count).IsEqualTo(1);
                await Assert.That(warnings[0].Contains(filePath, StringComparison.Ordinal)).IsTrue();

                FileSecurity repairedSecurity = new FileInfo(filePath).GetAccessControl();
                await Assert.That(repairedSecurity.AreAccessRulesProtected).IsTrue();
                await Assert.That(HasOnlyCurrentUserAndSystem(repairedSecurity)).IsTrue();
            }
            else
            {
                var store = new UnixOwnerOnlyFileStore();
                byte[] payload = Encoding.UTF8.GetBytes("{\"ok\":true}\n");
                await store.WriteAtomicallyAsync(filePath, (s, ct) => s.WriteAsync(payload, ct).AsTask(), CancellationToken.None);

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
                await Assert.That(warnings.Any(w => w.Contains(appDir, StringComparison.Ordinal))).IsTrue();
                await Assert.That(warnings.Any(w => w.Contains(filePath, StringComparison.Ordinal))).IsTrue();
                await Assert.That(File.GetUnixFileMode(appDir)).IsEqualTo(UnixOwnerOnlyFileStore.DirectoryMode);
                await Assert.That(File.GetUnixFileMode(filePath)).IsEqualTo(UnixOwnerOnlyFileStore.FileMode);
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
        foreach (AuthorizationRule raw in rules)
        {
            if (raw is not FileSystemAccessRule rule)
            {
                return false;
            }

            if (rule.IdentityReference.Equals(currentUser))
            {
                sawUser = true;
            }
            else if (!rule.IdentityReference.Equals(systemSid))
            {
                return false;
            }
        }

        return sawUser;
    }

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
    }
}
