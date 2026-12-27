using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CrossWireThresholdsTests
{
    private const string EvidenceRoot = "docs/evidence/0010b-cross-wire-cells";

    [Test, Timeout(10_000)]
    public async Task ThresholdsMatchContract(CancellationToken ct)
    {
        string committed = await File.ReadAllTextAsync(
            CrossWireEvidence.FilePath(EvidenceRoot + "/count-thresholds.json"),
            ct);
        string oracle = await File.ReadAllTextAsync(
            CrossWireEvidence.FilePath(EvidenceRoot + "/probes/count-thresholds.oracle.json"),
            ct);
        await Assert.That(FixtureJson.CanonicalEqual(committed, oracle)).IsTrue().Because("thresholds drifted");
        using JsonDocument document = JsonDocument.Parse(committed);
        await Assert.That(document.RootElement.GetArrayLength()).IsEqualTo(18);
        foreach (JsonElement entry in document.RootElement.EnumerateArray())
        {
            await Assert.That(entry.GetProperty("class").GetString()).IsNotEmpty();
            await Assert.That(entry.GetProperty("project").GetString()).IsNotEmpty();
            await Assert.That(entry.GetProperty("threshold").GetInt32()).IsGreaterThan(0);
        }
    }
}
