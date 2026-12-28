using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardContractThresholdsTests
{
    [Test]
    public async Task ThresholdsMatchParsedContractOracle(CancellationToken ct)
    {
        string root = DashboardContractEvidence.Root();
        using JsonDocument literal = JsonDocument.Parse(
            await File.ReadAllBytesAsync(DashboardContractEvidence.EvidencePath("count-thresholds.json"), ct));
        using JsonDocument oracle = JsonDocument.Parse(
            await File.ReadAllBytesAsync(Path.Combine(root, DashboardContractEvidence.Probes, "count-thresholds.oracle.json"), ct));
        await Assert.That(oracle.RootElement.GetArrayLength()).IsEqualTo(6);
        await Assert.That(JsonElement.DeepEquals(literal.RootElement, oracle.RootElement)).IsTrue()
            .Because("a lowered threshold in the committed file must fail this check");
    }
}
