using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardMonitorThresholdsTests
{
    [Test]
    public async Task ThresholdsMatchParsedContractOracle(CancellationToken ct)
    {
        string root = ObservabilityEvidence.Root();
        using JsonDocument literal = JsonDocument.Parse(
            await File.ReadAllBytesAsync(ObservabilityEvidence.EvidencePath("count-thresholds.json"), CancellationToken.None));
        using JsonDocument oracle = JsonDocument.Parse(
            await File.ReadAllBytesAsync(Path.Combine(root, ObservabilityEvidence.Probes, "count-thresholds.oracle.json"), CancellationToken.None));
        await Assert.That(oracle.RootElement.GetArrayLength()).IsEqualTo(15);
        await Assert.That(JsonElement.DeepEquals(literal.RootElement, oracle.RootElement)).IsTrue()
            .Because("a lowered threshold in the committed file must fail this check");
    }
}
