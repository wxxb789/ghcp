using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DecisionsThresholdsTests
{
    [Test]
    public async Task ThresholdsMatchParsedContractOracle(CancellationToken ct)
    {
        string root = DecisionsEvidence.Root();
        using JsonDocument literal = await DecisionsEvidence.EvidenceJsonAsync("count-thresholds.json", ct);
        using JsonDocument oracle = JsonDocument.Parse(await File.ReadAllBytesAsync(
            Path.Combine(root, DecisionsEvidence.Probes, "count-thresholds.oracle.json"), ct));
        await Assert.That(oracle.RootElement.GetArrayLength()).IsEqualTo(16);
        await Assert.That(JsonElement.DeepEquals(literal.RootElement, oracle.RootElement)).IsTrue()
            .Because("a lowered threshold in the committed file must fail this check");
    }
}
