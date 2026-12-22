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
            MsalRuntimeModule module = loader.Load(fullPath, MsalRuntimePins.Version, MsalRuntimePins.X64);
            try
            {
                await Assert.That(Fails(() => Directory.Move(held, moved))).IsTrue();
                await Assert.That(Fails(() => Directory.Delete(held))).IsTrue();
                await Assert.That(Directory.Exists(held)).IsTrue();
                await Assert.That(Directory.Exists(moved)).IsFalse();
            }
            finally
            {
                module.Handles?.Dispose();
            }

            Directory.Delete(native, recursive: true);
            await Assert.That(Directory.Exists(native)).IsFalse();
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }

        static bool Fails(Action operation)
        {
            try
            {
                operation();
                return false;
            }
            catch (IOException)
            {
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
        }
    }
}
