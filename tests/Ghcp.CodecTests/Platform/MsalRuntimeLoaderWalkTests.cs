using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeLoaderWalkTests
{
    private static readonly AuthenticodeVerifier.Outcome Pass = new(true, false, null);

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task VolumeRootIsWalkedFirstAndRefusedWhenItGrantsAuthenticatedUsersModify(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string fullPath = MsalRuntimeTestSupport.InstallPinnedImage(appDirectory);
            string root = Path.GetPathRoot(fullPath)!;
            var checkedPaths = new List<string>();
            var abi = new LoaderTestAbi { FakeLoadLibrary = true };
            using var loader = new MsalRuntimeLoader(abi, (_, _) => Pass, ancestorCheck: (path, user) =>
            {
                checkedPaths.Add(path);
                if (!string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
                {
                    return MsalRuntimePathSecurity.CheckAncestor(path, user);
                }

                var rejection = MsalRuntimePathSecurity.EvaluateAncestor(
                    new RawSecurityDescriptor(
                        "O:SYG:SYD:PAI(A;OICI;FA;;;SY)(A;;0x001301BF;;;AU)"),
                    new SecurityIdentifier(user));
                return rejection is null
                    ? null
                    : MsalRuntimePathSecurity.FormatAncestorRejection(path, rejection);
            });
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
            await Assert.That(error!.Message).Contains("ancestor " + root);
            await Assert.That(error.Message).Contains("ace-dangerous-rights");
            await Assert.That(checkedPaths[0]).IsEqualTo(root);
            await Assert.That(abi.LoadLibraryCalls.Count).IsEqualTo(0);
            await Assert.That(loader.VerifiedPath).IsNull();
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }
}
