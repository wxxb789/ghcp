using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class M365DashboardThresholdsTests
{
    [Test]
    public async Task ThresholdsMatchContract(CancellationToken ct)
    {
        string root = M365DashboardEvidence.Root();
        using JsonDocument literal = JsonDocument.Parse(
            await File.ReadAllBytesAsync(M365DashboardEvidence.EvidencePath("count-thresholds.json"), ct));
        using JsonDocument oracle = JsonDocument.Parse(
            await File.ReadAllBytesAsync(Path.Combine(root, M365DashboardEvidence.Probes, "count-thresholds.oracle.json"), ct));

        await Assert.That(oracle.RootElement.GetArrayLength()).IsEqualTo(6);
        await Assert.That(JsonElement.DeepEquals(literal.RootElement, oracle.RootElement)).IsTrue()
            .Because("a lowered threshold in the committed file must fail this check");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
