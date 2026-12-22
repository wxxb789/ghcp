using System.Runtime.Versioning;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeLoaderFailureTests
{
    private static readonly AuthenticodeVerifier.Outcome Pass = new(true, false, null);

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments("pin", "MSALRuntime image pin mismatch")]
    [Arguments("policy", "policy refused test signature")]
    [Arguments("verifier", "verifier exploded")]
    [Arguments("final-path", "final path mismatch")]
    [Arguments("load", "MSALRuntime load failed")]
    [Arguments("identity", "loaded module file identity mismatch")]
    public async Task FailedLoadClosesWalkedDirectoryHandlesAndLeavesTheTreeDeletable(
        string stage, string expected, CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        string native = Path.Combine(appDirectory, "native");
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            var abi = new LoaderTestAbi();
            Func<nint, string, AuthenticodeVerifier.Outcome> verify = (_, _) => Pass;
            switch (stage)
            {
                case "pin":
                    abi.FakeLoadLibrary = true;
                    MsalRuntimeTestSupport.FlipTextSectionByte(fullPath, fullPath);
                    break;
                case "policy":
                    abi.FakeLoadLibrary = true;
                    verify = (_, _) => new AuthenticodeVerifier.Outcome(false, false, "policy refused test signature");
                    break;
                case "verifier":
                    abi.FakeLoadLibrary = true;
                    verify = (_, _) => throw new InvalidOperationException("verifier exploded");
                    break;
                case "final-path":
                    abi.FakeLoadLibrary = true;
                    abi.FakeDirectoryHandles = true;
                    abi.FakeNativeFinalPath =
                        @"\\?\Volume{00000000-0000-0000-0000-000000000000}\ghcp-original\native";
                    break;
                case "load":
                    abi.FailLoadLibrary = true;
                    break;
                case "identity":
                    abi.FakeLoadLibrary = true;
                    string other = Path.Combine(appDirectory, "other.dll");
                    File.Copy(fullPath, other);
                    abi.LoadedModulePathOverride = other;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(stage));
            }

            using var loader = new MsalRuntimeLoader(abi, verify);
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
            await Assert.That(error!.Message).Contains(expected);
            await Assert.That(abi.LiveFakeHandles).IsEqualTo(0);
            await Assert.That(loader.HeldHandleCount).IsEqualTo(0);
            await Assert.That(loader.VerifiedPath).IsNull();
            Directory.Delete(native, recursive: true);
            await Assert.That(Directory.Exists(native)).IsFalse();
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }
}
