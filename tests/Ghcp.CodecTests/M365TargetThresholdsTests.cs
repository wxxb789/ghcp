using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class M365TargetThresholdsTests
{
    [Test, Timeout(10_000)]
    public async Task ThresholdsMatchContract(CancellationToken ct)
    {
        string root = M365TargetEvidence.Root();
        using JsonDocument literal = JsonDocument.Parse(
            await File.ReadAllBytesAsync(M365TargetEvidence.EvidencePath("count-thresholds.json"), ct));
        using JsonDocument oracle = JsonDocument.Parse(
            await File.ReadAllBytesAsync(Path.Combine(root, M365TargetEvidence.Probes, "count-thresholds.oracle.json"), ct));

        await Assert.That(oracle.RootElement.GetArrayLength()).IsEqualTo(13);
        await Assert.That(JsonElement.DeepEquals(literal.RootElement, oracle.RootElement)).IsTrue()
            .Because("a lowered threshold in the committed file must fail this check");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
