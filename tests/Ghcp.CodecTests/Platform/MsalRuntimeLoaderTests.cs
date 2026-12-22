using System.Reflection;
using System.Runtime.Versioning;
using System.Security.Principal;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeLoaderTests
{
    private static readonly AuthenticodeVerifier.Outcome Pass = new(true, false, null);

    [Test, RunOn(OS.Windows), NotInParallel, Timeout(10_000)]
    public async Task PostLoadFileIdentityMismatchFreesModuleWithoutPublishingPath(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string pinned = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            string other = Path.Combine(appDirectory, "other.dll");
            File.Copy(pinned, other);
            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            FieldInfo processPath = typeof(MsalRuntimeLoader).GetField(
                "processVerifiedPath", BindingFlags.Static | BindingFlags.NonPublic)!;
            string? previousProcessPath = (string?)processPath.GetValue(null);
            var loader = new MsalRuntimeLoader(abi, (_, _) => Pass,
                afterLoad: () => abi.LoadedModulePathOverride = other);
            string? failure = null;
            try
            {
                loader.Load(pinned, MsalRuntimePins.Version, MsalRuntimePins.X64, ct);
            }
            catch (InvalidOperationException ex)
            {
                failure = ex.Message;
            }
            finally
            {
                loader.Dispose();
            }

            await Assert.That((failure, string.Join(",", abi.FreeLibraryCalls), loader.VerifiedPath,
                    (string?)processPath.GetValue(null)))
                .IsEqualTo(("MSALRuntime path rejected: loaded module file identity mismatch",
                    "0x5000", (string?)null, previousProcessPath));
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task LoaderCallsLoadLibraryExWOnceWithAbsolutePathZeroFileAndSystem32Only(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using var loader = new MsalRuntimeLoader(abi, (_, _) => Pass);
            MsalRuntimeModule module = loader.Load(fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64, ct);
            try
            {
                await Assert.That(module.Handle).IsEqualTo(abi.FakeModule);
                await Assert.That(loader.VerifiedPath).IsEqualTo(fullPath);
                await Assert.That(abi.LoadLibraryCalls.Count).IsEqualTo(1);
                (string path, nint file, uint flags) = abi.LoadLibraryCalls.Single();
                await Assert.That(path).IsEqualTo(fullPath);
                await Assert.That(Path.IsPathFullyQualified(path)).IsTrue();
                await Assert.That(file).IsEqualTo(0);
                // A literal pin: the loader must pass LOAD_LIBRARY_SEARCH_SYSTEM32 only, never the
                // DLL-load-directory flag that would let a cache-directory sibling satisfy an import.
                await Assert.That(flags).IsEqualTo(0x800u);
                await Assert.That(abi.FreeLibraryCalls.Count).IsEqualTo(0);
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
    public async Task FlippedCachedByteIsRefusedByNormativePinBeforeLoad(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            MsalRuntimeTestSupport.FlipTextSectionByte(fullPath, fullPath);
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
            await Assert.That(error!.Message).Contains("MSALRuntime image pin mismatch");
            await Assert.That(abi.LoadLibraryCalls.Count).IsEqualTo(0);
            await Assert.That(loader.VerifiedPath).IsNull();
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task LoadOpensVerifiedFileWithShareReadOnlyAndReparseSafeIdentityCheck(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using var loader = new MsalRuntimeLoader(abi, (_, _) => Pass);
            MsalRuntimeModule module = loader.Load(fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64, ct);

            (string Path, uint Access, uint Share, uint Flags)[] opens = abi.Opens
                .Where(open => string.Equals(open.Path, fullPath, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            module.Handles?.Dispose();
            await Assert.That(opens.Length).IsEqualTo(2);
            await Assert.That(opens[0]).IsEqualTo((fullPath, 0x80000000u, 0x00000001u, 0x00200000u));
            await Assert.That(opens[1]).IsEqualTo((fullPath, 0x00000080u, 0x00000007u, 0x00200000u));
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task RejectionAfterReleaseDoesNotDeleteConcurrentReplacement(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            string backup = Path.Combine(appDirectory, "old-malware.dll");
            bool replaced = false;
            var abi = new LoaderTestAbi
            {
                FakeLoadLibrary = true,
                OnFileHandleClosed = path =>
                {
                    if (replaced || !string.Equals(path, fullPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    replaced = true;
                    string replacement = Path.Combine(Path.GetDirectoryName(fullPath)!, ".replacement");
                    File.Copy(fullPath, replacement);
                    File.Move(fullPath, backup);
                    File.Move(replacement, fullPath);
                },
            };
            using var loader = new MsalRuntimeLoader(
                abi, (_, _) => new AuthenticodeVerifier.Outcome(false, false, "policy refused test signature"));
            MsalRuntimeImageRejectedException? error = null;
            try
            {
                _ = loader.Load(fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64, ct, removeRejected: true);
            }
            catch (MsalRuntimeImageRejectedException ex)
            {
                error = ex;
            }

            await Assert.That(replaced).IsTrue();
            await Assert.That(error).IsNotNull();
            await Assert.That(error!.Removed).IsFalse();
            // The quarantine rename runs on the identity-verified handle only, so the replacement that
            // appeared at the same path is never renamed by the older rejection.
            await Assert.That(abi.RenameCalls.Count).IsEqualTo(0);
            await Assert.That(Directory.GetFiles(appDirectory, "*.bad-*")).IsEmpty();
            await Assert.That(File.Exists(fullPath)).IsTrue();
            await Assert.That(File.Exists(backup)).IsTrue();
            await Assert.That(abi.LoadLibraryCalls.Count).IsEqualTo(0);
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task RefusedDeletionQuarantinesTheVerifiedHandleAndNeverThePath(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            var abi = new LoaderTestAbi { FakeLoadLibrary = true, RefuseDisposition = true };
            using var loader = new MsalRuntimeLoader(
                abi, (_, _) => new AuthenticodeVerifier.Outcome(false, false, "policy refused test signature"));
            MsalRuntimeImageRejectedException? error = null;
            try
            {
                _ = loader.Load(fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64, ct, removeRejected: true);
            }
            catch (MsalRuntimeImageRejectedException ex)
            {
                error = ex;
            }

            await Assert.That(error).IsNotNull();
            await Assert.That(error!.Removed).IsTrue();
            await Assert.That(abi.RenameCalls.Count).IsEqualTo(1);
            (nint handle, string destination) = abi.RenameCalls[0];
            // The rename names the file object of the handle opened with DELETE access for the identity
            // check, so a file swapped in at the same path can never be moved instead.
            await Assert.That(abi.DeleteHandles.Contains(handle)).IsTrue();
            await Assert.That(Path.GetDirectoryName(destination)).IsEqualTo(Path.GetDirectoryName(fullPath));
            await Assert.That(
                Path.GetFileName(destination).StartsWith(Path.GetFileName(fullPath) + ".bad-", StringComparison.Ordinal))
                .IsTrue();
            await Assert.That(File.Exists(fullPath)).IsFalse();
            await Assert.That(File.Exists(destination)).IsTrue();
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task JunctionInsideNativePathRefused(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        string targetDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        string junction = string.Empty;
        try
        {
            string targetNative = Path.Combine(targetDirectory, "native");
            Directory.CreateDirectory(Path.Combine(targetNative, "msalruntime", MsalRuntimePins.Version, "win-x64"));
            File.Copy(MsalRuntimeTestSupport.CachedImage(),
                Path.Combine(targetNative, "msalruntime", MsalRuntimePins.Version, "win-x64", "msalruntime.dll"));
            string native = Path.Combine(appDirectory, "native");
            MsalRuntimePathSecurity.CreateProtectedDirectory(
                native, new SecurityIdentifier(MsalRuntimePathSecurity.CurrentUserSid()));
            junction = Path.Combine(native, "msalruntime");
            MsalRuntimeTestSupport.CreateJunction(junction, Path.Combine(targetNative, "msalruntime"));
            string fullPath = Path.Combine(junction, MsalRuntimePins.Version, "win-x64", "msalruntime.dll");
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
            await Assert.That(error!.Message).Contains("reparse point in native path");
            await Assert.That(abi.LoadLibraryCalls.Count).IsEqualTo(0);
        }
        finally
        {
            if (junction.Length > 0)
            {
                MsalRuntimeTestSupport.DeleteJunctionOrDirectory(junction);
            }

            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
            MsalRuntimeTestSupport.DeleteAppDirectory(targetDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task JunctionCreatedAfterWalkCaughtByFinalPathCompare(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            string native = Path.Combine(appDirectory, "native");
            string targetNative = Path.Combine(appDirectory, "junction-target", "native");
            string targetFull = Path.Combine(
                targetNative, "msalruntime", MsalRuntimePins.Version, "win-x64", "msalruntime.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(targetFull)!);
            File.Copy(MsalRuntimeTestSupport.CachedImage(), targetFull);
            var abi = new LoaderTestAbi
            {
                FakeLoadLibrary = true,
                FakeDirectoryHandles = true,
                FakeNativeFinalPath = @"\\?\Volume{00000000-0000-0000-0000-000000000000}\ghcp-original\native",
            };
            Action afterWalk = () =>
            {
                Directory.Delete(native, recursive: true);
                MsalRuntimeTestSupport.CreateJunction(native, targetNative);
            };
            using var loader = new MsalRuntimeLoader(abi, (_, _) => Pass, afterWalk);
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
            await Assert.That(error!.Message).Contains("final path mismatch");
            await Assert.That(abi.LoadLibraryCalls.Count).IsEqualTo(0);
        }
        finally
        {
            string native = Path.Combine(appDirectory, "native");
            if (MsalRuntimePathSecurity.IsReparsePoint(native))
            {
                MsalRuntimeTestSupport.DeleteJunctionOrDirectory(native);
            }

            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task ConcurrentLoadsOnOneLoaderSerializeHandlesAndState(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using var loader = new MsalRuntimeLoader(abi, (_, _) => Pass);
            Task<MsalRuntimeModule>[] loads = Enumerable.Range(0, 8)
                .Select(_ => Task.Run(
                    () => loader.Load(fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64, ct), ct))
                .ToArray();
            MsalRuntimeModule[] modules = await Task.WhenAll(loads);

            try
            {
                await Assert.That(modules.All(module => module.Handle == abi.FakeModule)).IsTrue();
                await Assert.That(loader.VerifiedPath).IsEqualTo(fullPath);
                foreach (MsalRuntimeModule module in modules)
                {
                    loader.Adopt(module);
                }

                await Assert.That(loader.HeldHandleCount).IsEqualTo(modules.Length * 4);
                loader.Dispose();
                await Assert.That(loader.HeldHandleCount).IsEqualTo(0);
            }
            finally
            {
                foreach (MsalRuntimeModule module in modules)
                {
                    module.Handles?.Dispose();
                }

                loader.Dispose();
            }
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task PureSddlAncestorVectorsAndGenericMappingAndInheritOnly(CancellationToken ct)
    {
        string current = MsalRuntimePathSecurity.CurrentUserSid();
        await Assert.That(MsalRuntimePathSecurity.IsAncestorSafe(
            "O:SYG:SYD:PAI(A;;FA;;;BA)(A;;0x00010000;;;AU)", current)).IsFalse();
        await Assert.That(MsalRuntimePathSecurity.IsAncestorSafe(
            "O:SYG:SYD:PAI(A;;0x00040000;;;AU)", current)).IsFalse();
        await Assert.That(MsalRuntimePathSecurity.IsAncestorSafe(
            $"O:{MsalRuntimePathSecurity.TrustedInstallerSid}G:SYD:PAI(A;IO;0xE0010000;;;AU)(A;;0x4;;;AU)",
            current)).IsTrue();
        await Assert.That(MsalRuntimePathSecurity.IsAncestorSafe(
            "O:SYG:SYD:PAI(A;;0x001301BF;;;AU)", current)).IsFalse();
        await Assert.That(MsalRuntimePathSecurity.IsAncestorSafe(
            "O:SYG:SYD:PAI(A;;GA;;;AU)", current)).IsFalse();
        await Assert.That(MsalRuntimePathSecurity.IsAncestorSafe(
            "O:SYG:SYD:PAI(D;;GA;;;AU)", current)).IsTrue();
        await Assert.That(MsalRuntimePathSecurity.MapGeneric(0x10000000) & 0x001F01FFu).IsEqualTo(0x001F01FFu);
        await Assert.That(MsalRuntimePathSecurity.MapGeneric(0x80000000) & 0x00120089u).IsEqualTo(0x00120089u);

        string system = MsalRuntimePathSecurity.SystemSid;
        await Assert.That(MsalRuntimePathSecurity.IsNativeDirectoryTrusted(
            $"O:{current}G:SYD:PAI(A;OICI;FA;;;{current})(A;OICI;FA;;;{system})", current)).IsTrue();
        await Assert.That(MsalRuntimePathSecurity.IsNativeDirectoryTrusted(
            $"O:{current}G:SYD:AI(A;OICI;FA;;;{current})(A;OICI;FA;;;{system})", current)).IsFalse();
        await Assert.That(MsalRuntimePathSecurity.IsNativeDirectoryTrusted(
            $"O:SYG:SYD:PAI(A;OICI;FA;;;{current})(A;OICI;FA;;;{system})", current)).IsFalse();
        await Assert.That(MsalRuntimePathSecurity.IsNativeDirectoryTrusted(
            $"O:{current}G:SYD:PAI(A;OICI;FA;;;{current})(A;OICI;FA;;;{system})(A;;FA;;;AU)", current)).IsFalse();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task DefaultLocalAppDataChainPassesAncestorCheck(CancellationToken ct)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string current = MsalRuntimePathSecurity.CurrentUserSid();
        await Assert.That(MsalRuntimePathSecurity.CheckAncestor(local, current)).IsNull();
        string testsRoot = Path.Combine(local, "ghcp-tests");
        Directory.CreateDirectory(testsRoot);
        await Assert.That(MsalRuntimePathSecurity.CheckAncestor(testsRoot, current)).IsNull();
        await Assert.That(MsalRuntimePathSecurity.CheckAncestor(@"C:\", current)).IsNull();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments(2u, "removable")]
    [Arguments(4u, "remote")]
    public async Task RemovableAndRemoteVolumesAreRefused(uint driveType, string cause, CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = Path.Combine(
                appDirectory, "native", "msalruntime", MsalRuntimePins.Version, "win-x64", "msalruntime.dll");
            var abi = new LoaderTestAbi { FakeLoadLibrary = true, DriveTypeOverride = driveType };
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

            await Assert.That(cause == "removable" || cause == "remote").IsTrue();
            await Assert.That(error).IsNotNull();
            await Assert.That(error!.Message).Contains("volume is not a fixed local drive");
            await Assert.That(abi.LoadLibraryCalls.Count).IsEqualTo(0);
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments("FAT32")]
    public async Task NonNtfsFileSystemIsRefused(string fileSystem, CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = Path.Combine(
                appDirectory, "native", "msalruntime", MsalRuntimePins.Version, "win-x64", "msalruntime.dll");
            var abi = new LoaderTestAbi { FakeLoadLibrary = true, FileSystemOverride = fileSystem };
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
            await Assert.That(error!.Message).Contains("unsupported file system " + fileSystem);
            await Assert.That(abi.LoadLibraryCalls.Count).IsEqualTo(0);
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments(@"\\?\UNC\server\share\ghcp")]
    [Arguments(@"\\server\share\ghcp")]
    public async Task UncAndRemoteUncPathsAreRefused(string path, CancellationToken ct)
    {
        var abi = new LoaderTestAbi { FakeLoadLibrary = true };
        using var loader = new MsalRuntimeLoader(abi, (_, _) => Pass);
        InvalidOperationException? error = null;
        try
        {
            _ = loader.Load(Path.Combine(path, "native", "msalruntime", MsalRuntimePins.Version, "win-x64", "msalruntime.dll"),
                MsalRuntimePins.Version, MsalRuntimePins.X64, ct);
        }
        catch (InvalidOperationException ex)
        {
            error = ex;
        }
        catch (ArgumentException ex)
        {
            error = new InvalidOperationException(ex.Message, ex);
        }

        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Message).Contains("non-local native path");
        await Assert.That(abi.LoadLibraryCalls.Count).IsEqualTo(0);
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task RealPinnedDllLoadsWithProtectedCacheDirectoryAndStaysUnwritableAndUndeletable(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        MsalRuntimeModule? module = null;
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            var abi = new LoaderTestAbi { FakeLoadLibrary = false };
            using var loader = new MsalRuntimeLoader(abi);
            module = loader.Load(fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64, ct);
            await Assert.That(module.Handle).IsNotEqualTo(0);
            await Assert.That(loader.VerifiedPath).IsEqualTo(fullPath);
            string native = Path.Combine(appDirectory, "native");
            await Assert.That(MsalRuntimeTestSupport.IsProtectedUserSystemDacl(native)).IsTrue();
            await Assert.That(MsalRuntimeTestSupport.IsProtectedUserSystemDacl(
                Path.Combine(native, "msalruntime"))).IsTrue();
            await Assert.That(MsalRuntimeTestSupport.IsProtectedUserSystemDacl(
                Path.Combine(native, "msalruntime", MsalRuntimePins.Version))).IsTrue();
            await Assert.That(MsalRuntimeTestSupport.IsProtectedUserSystemDacl(
                Path.Combine(native, "msalruntime", MsalRuntimePins.Version, "win-x64"))).IsTrue();

            bool writable = false;
            try
            {
                using FileStream write = new(fullPath, FileMode.Open, FileAccess.Write, FileShare.None);
                writable = true;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            bool deletable = false;
            try
            {
                File.Delete(fullPath);
                deletable = true;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            await Assert.That(writable).IsFalse();
            await Assert.That(deletable).IsFalse();
            await Assert.That(abi.LoadLibraryCalls.Count).IsEqualTo(1);
        }
        finally
        {
            module?.Handles?.Dispose();
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task ResolverCallsGetModuleHandleExWPerInvocationAndModuleSurvivesOneFreeLibrary(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        MsalRuntimeModule? module = null;
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            var abi = new LoaderTestAbi { FakeLoadLibrary = false };
            using var loader = new MsalRuntimeLoader(abi);
            module = loader.Load(fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64, ct);
            await Assert.That(module.Handle).IsNotEqualTo(0);
            abi.ModuleHandleCalls.Clear();
            nint first = loader.ResolveLibrary("msalruntime.dll");
            nint second = loader.ResolveLibrary("msalruntime.dll");
            await Assert.That(first).IsNotEqualTo(0);
            await Assert.That(second).IsNotEqualTo(0);
            await Assert.That(abi.ModuleHandleCalls.Count).IsEqualTo(2);
            await Assert.That(abi.ModuleHandleCalls.All(call => call.Flags == 0 && call.Name == fullPath)).IsTrue();

            await Assert.That(MsalRuntimeSelfCheck.Check(
                MsalRuntimeNative.Instance, first, ["MSALRUNTIME_Startup"])).IsNull();
            await Assert.That(abi.FreeLibrary(first)).IsTrue();
            await Assert.That(abi.FreeLibraryCalls.Count).IsEqualTo(1);
            await Assert.That(abi.GetModuleHandleExW(2, fullPath, out nint unchanged)).IsTrue();
            await Assert.That(unchanged).IsNotEqualTo(0);
            await Assert.That(MsalRuntimeSelfCheck.Check(
                MsalRuntimeNative.Instance, unchanged, ["MSALRUNTIME_Startup"])).IsNull();
        }
        finally
        {
            module?.Handles?.Dispose();
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }
}
