using System.Runtime.Versioning;
using Ghcp.Platform.Windows;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimeFileIdentityTests
{
    private static readonly MsalRuntimeAbi.ByHandleFileInfo Legacy = new()
    {
        VolumeSerialNumber = 7,
        FileIndexHigh = 0,
        FileIndexLow = 5,
    };

    [Test, Timeout(10_000)]
    public async Task RefsIdentitiesCompareTheWhole128BitId(CancellationToken ct)
    {
        MsalRuntimeFileIdentity subject = Capture(7, 5, 0x9);

        await Assert.That(subject.Wide).IsTrue();
        await Assert.That(subject.Matches(Capture(7, 5, 0x9))).IsTrue();
        // A 64-bit comparison would call these equal: only the high half of the ReFS id differs.
        await Assert.That(subject.Matches(Capture(7, 5, 0xA))).IsFalse();
        await Assert.That(subject.Matches(Capture(8, 5, 0x9))).IsFalse();
        await Assert.That(subject.Matches(Capture(7, 6, 0x9))).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task WideAndNarrowIdentitiesAreDifferentFormatsAndNeverMatch(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        MsalRuntimeFileIdentity wide = Capture(7, 5, 0);
        MsalRuntimeFileIdentity narrow = MsalRuntimeFileIdentity.Capture(new NoFileIdAbi(), 1, Legacy);

        await Assert.That(wide.Wide).IsTrue();
        await Assert.That(narrow.Wide).IsFalse();
        // The low halves are identical, so comparing them would call a ReFS id and a legacy index equal.
        await Assert.That(wide.Matches(narrow)).IsFalse();
        await Assert.That(narrow.Matches(wide)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnsupportedFileIdInfoFallsBackToTheLegacyIndex(CancellationToken ct)
    {
        MsalRuntimeFileIdentity fallback = MsalRuntimeFileIdentity.Capture(new NoFileIdAbi(), 1, Legacy);
        var other = Legacy;
        other.FileIndexLow = 6;

        await Assert.That(fallback.Wide).IsFalse();
        await Assert.That(fallback.Matches(MsalRuntimeFileIdentity.Capture(new NoFileIdAbi(), 1, Legacy))).IsTrue();
        await Assert.That(fallback.Matches(MsalRuntimeFileIdentity.Capture(new NoFileIdAbi(), 1, other))).IsFalse();
    }

    private static MsalRuntimeFileIdentity Capture(ulong volume, ulong low, ulong high) =>
        MsalRuntimeFileIdentity.Capture(new WideFileIdAbi(volume, low, high), 1, Legacy);

    private sealed class WideFileIdAbi(ulong volume, ulong low, ulong high) : MsalRuntimeAbi
    {
        internal override bool GetFileIdInfo(nint handle, out FileIdInfo info)
        {
            info = new FileIdInfo { VolumeSerialNumber = volume, FileIdLow = low, FileIdHigh = high };
            return true;
        }
    }

    private sealed class NoFileIdAbi : MsalRuntimeAbi
    {
    }
}
