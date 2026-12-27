using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardAccountThresholdsTests
{
    [Test]
    public async Task ThresholdsMatchParsedContractOracle(CancellationToken ct)
    {
        string root = DashboardAccountEvidence.Root();
        using JsonDocument literal = JsonDocument.Parse(
            await File.ReadAllBytesAsync(DashboardAccountEvidence.EvidencePath("count-thresholds.json"), ct));
        using JsonDocument oracle = JsonDocument.Parse(
            await File.ReadAllBytesAsync(Path.Combine(root, DashboardAccountEvidence.Probes, "count-thresholds.oracle.json"), ct));
        await Assert.That(oracle.RootElement.GetArrayLength()).IsEqualTo(8);
        await Assert.That(JsonElement.DeepEquals(literal.RootElement, oracle.RootElement)).IsTrue()
            .Because("a lowered threshold in the committed file must fail this check");
    }
}
