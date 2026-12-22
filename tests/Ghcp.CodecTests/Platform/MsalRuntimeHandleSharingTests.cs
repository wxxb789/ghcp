using System.Runtime.Versioning;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeHandleSharingTests
{
    private static readonly AuthenticodeVerifier.Outcome Pass = new(true, false, null);

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task HeldNativeDirectoriesCannotBeRenamedOrDeletedUntilTheModuleIsReleased(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        string native = Path.Combine(appDirectory, "native");
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            string held = Path.GetDirectoryName(fullPath)!;
            string moved = Path.Combine(appDirectory, "moved-native");
            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using var loader = new MsalRuntimeLoader(abi, (_, _) => Pass);
            MsalRuntimeModule module = loader.Load(fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64, ct);
            try
            {
                await Assert.That(SharingViolation(() => Directory.Move(held, moved))).IsTrue();
                await Assert.That(SharingViolation(() => Directory.Delete(held))).IsTrue();
                await Assert.That(Directory.Exists(held)).IsTrue();
                await Assert.That(Directory.Exists(moved)).IsFalse();
            }
            finally
            {
                module.Handles?.Dispose();
            }

            // The same directory is deletable once nothing holds it, so the refusal above was the held
            // handle and not the directory simply being non-empty.
            Directory.Delete(native, recursive: true);
            await Assert.That(Directory.Exists(native)).IsFalse();
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }

        static bool SharingViolation(Action operation)
        {
            try
            {
                operation();
                return false;
            }
            catch (IOException error)
            {
                // ERROR_DIR_NOT_EMPTY (0x80070091) is not a sharing violation: only the held handle is.
                return error.HResult == unchecked((int)0x80070020);
            }
        }
    }
}
