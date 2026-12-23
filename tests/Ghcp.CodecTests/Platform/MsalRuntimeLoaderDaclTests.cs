using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeLoaderDaclTests
{
    private static readonly AuthenticodeVerifier.Outcome Pass = new(true, false, null);

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task WrongDaclOnUserOwnedNativeDirectoryIsRepaired(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            string native = Path.Combine(appDirectory, "native");
            var security = new DirectoryInfo(native).GetAccessControl();
            security.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
            var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
            security.AddAccessRule(new FileSystemAccessRule(
                everyone, FileSystemRights.Modify | FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(native).SetAccessControl(security);
            await Assert.That(MsalRuntimeTestSupport.IsProtectedUserSystemDacl(native)).IsFalse();

            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using var loader = new MsalRuntimeLoader(abi, (_, _) => Pass);
            MsalRuntimeModule module = loader.Load(fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64, ct);
            try
            {
                await Assert.That(module.Handle).IsEqualTo(abi.FakeModule);
                await Assert.That(MsalRuntimeTestSupport.IsProtectedUserSystemDacl(native)).IsTrue();
                await Assert.That(MsalRuntimeTestSupport.IsProtectedUserSystemDacl(
                    Path.Combine(native, "msalruntime", MsalRuntimePins.Version, "win-x64"))).IsTrue();
            }
            finally
            {
                module.Handles?.Dispose();
            }
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task WrongDaclGrantingUserOnlyModifyIsRepaired(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            string native = Path.Combine(appDirectory, "native");
            var user = new SecurityIdentifier(MsalRuntimePathSecurity.CurrentUserSid());
            var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
            var system = new SecurityIdentifier(MsalRuntimePathSecurity.SystemSid);
            const InheritanceFlags inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                user, FileSystemRights.Modify, inheritance, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                everyone, FileSystemRights.Modify, inheritance, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                system, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(native).SetAccessControl(security);
            await Assert.That(MsalRuntimeTestSupport.IsProtectedUserSystemDacl(native)).IsFalse();

            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using var loader = new MsalRuntimeLoader(abi, (_, _) => Pass);
            MsalRuntimeModule module = loader.Load(fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64, ct);

            try
            {
                await Assert.That(module.Handle).IsEqualTo(abi.FakeModule);
                DirectorySecurity repaired = new DirectoryInfo(native).GetAccessControl(
                    AccessControlSections.Owner | AccessControlSections.Access);
                await Assert.That(repaired.GetOwner(typeof(SecurityIdentifier))).IsEqualTo(user);
                await Assert.That(repaired.AreAccessRulesProtected).IsTrue();
                string[] actual = repaired.GetAccessRules(true, true, typeof(SecurityIdentifier))
                    .Cast<FileSystemAccessRule>()
                    .Select(rule =>
                        $"{((SecurityIdentifier)rule.IdentityReference).Value}|{rule.AccessControlType}|{rule.FileSystemRights}|{rule.InheritanceFlags}|{rule.PropagationFlags}")
                    .Order(StringComparer.Ordinal)
                    .ToArray();
                string[] expected = new[]
                {
                    $"{user.Value}|{AccessControlType.Allow}|{FileSystemRights.FullControl}|{inheritance}|{PropagationFlags.None}",
                    $"{system.Value}|{AccessControlType.Allow}|{FileSystemRights.FullControl}|{inheritance}|{PropagationFlags.None}",
                }.Order(StringComparer.Ordinal).ToArray();
                await Assert.That(actual.SequenceEqual(expected)).IsTrue();
                await Assert.That(MsalRuntimeTestSupport.IsProtectedUserSystemDacl(
                    Path.Combine(native, "msalruntime", MsalRuntimePins.Version, "win-x64"))).IsTrue();
            }
            finally
            {
                module.Handles?.Dispose();
            }
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task ProtectedDaclGrantingModifyOnlyIsRepairedToFullControl(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            string native = Path.Combine(appDirectory, "native");
            var user = new SecurityIdentifier(MsalRuntimePathSecurity.CurrentUserSid());
            var system = new SecurityIdentifier(MsalRuntimePathSecurity.SystemSid);
            const InheritanceFlags inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                user, FileSystemRights.Modify, inheritance, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                system, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(native).SetAccessControl(security);
            FileSystemAccessRule userBefore = new DirectoryInfo(native)
                .GetAccessControl(AccessControlSections.Access)
                .GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Single(rule => (SecurityIdentifier)rule.IdentityReference == user);
            await Assert.That((uint)userBefore.FileSystemRights & 0x001F01FFu).IsNotEqualTo(0x001F01FFu);

            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using var loader = new MsalRuntimeLoader(abi, (_, _) => Pass);
            MsalRuntimeModule module = loader.Load(fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64, ct);

            try
            {
                await Assert.That(module.Handle).IsEqualTo(abi.FakeModule);
                string[] after = new[]
                {
                    $"{user.Value}|{AccessControlType.Allow}|{FileSystemRights.FullControl}|{inheritance}|{PropagationFlags.None}",
                    $"{system.Value}|{AccessControlType.Allow}|{FileSystemRights.FullControl}|{inheritance}|{PropagationFlags.None}",
                }.Order(StringComparer.Ordinal).ToArray();
                await Assert.That(DaclRules(native).Order(StringComparer.Ordinal).SequenceEqual(after)).IsTrue();
            }
            finally
            {
                module.Handles?.Dispose();
            }
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task DaclRepairFailureReportsCouldNotSecureNativeDirectory(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            string native = Path.Combine(appDirectory, "native");
            var user = new SecurityIdentifier(MsalRuntimePathSecurity.CurrentUserSid());
            var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
            var system = new SecurityIdentifier(MsalRuntimePathSecurity.SystemSid);
            var ownerRights = new SecurityIdentifier("S-1-3-4");
            const InheritanceFlags inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                ownerRights, FileSystemRights.Modify, inheritance, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                user, FileSystemRights.Modify, inheritance, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                everyone, FileSystemRights.Modify, inheritance, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                system, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(native).SetAccessControl(security);

            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using var loader = new MsalRuntimeLoader(abi, (_, _) => Pass);
            InvalidOperationException? error = null;
            try
            {
                _ = loader.Load(fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64, ct);
            }
            catch (InvalidOperationException ex)
            {
                error = ex;
            }

            await Assert.That(error).IsNotNull();
            await Assert.That(error!.Message)
                .IsEqualTo($"MSALRuntime path rejected: could not secure native directory: {native}");
            await Assert.That(abi.LoadLibraryCalls.Count).IsEqualTo(0);
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task NativeDirectoryOwnedByAnotherSidIsRefusedNeverAdopted(CancellationToken ct)
    {
        bool elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent())
            .IsInRole(WindowsBuiltInRole.Administrator);
        if (!elevated)
        {
            if (string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase))
            {
                await Assert.That("CI requires elevated process for owner row").IsEqualTo("not elevated");
            }

            Skip.Test("requires an elevated process to change directory ownership");
        }

        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            string native = Path.Combine(appDirectory, "native");
            var security = new DirectoryInfo(native).GetAccessControl();
            var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            security.SetOwner(administrators);
            new DirectoryInfo(native).SetAccessControl(security);
            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using var loader = new MsalRuntimeLoader(abi, (_, _) => Pass);
            InvalidOperationException? error = null;
            try
            {
                _ = loader.Load(fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64, ct);
            }
            catch (InvalidOperationException ex)
            {
                error = ex;
            }

            await Assert.That(error).IsNotNull();
            await Assert.That(error!.Message).Contains("owned by another principal");
            var after = new DirectoryInfo(native).GetAccessControl().GetOwner(typeof(SecurityIdentifier));
            await Assert.That(after).IsEqualTo(administrators);
            await Assert.That(abi.LoadLibraryCalls.Count).IsEqualTo(0);
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    private static string[] DaclRules(string path) =>
        new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access)
            .GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Select(rule =>
                $"{((SecurityIdentifier)rule.IdentityReference).Value}|{rule.AccessControlType}|{rule.FileSystemRights}|{rule.InheritanceFlags}|{rule.PropagationFlags}")
            .ToArray();
}
