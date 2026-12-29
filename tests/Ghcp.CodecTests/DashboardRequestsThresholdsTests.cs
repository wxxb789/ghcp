using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardRequestsThresholdsTests
{
    [Test]
    public async Task ThresholdsMatchParsedEvidenceInOrder(CancellationToken ct)
    {
        using JsonDocument counts = await DashboardRequestsEvidence.ReadAsync(DashboardRequestsEvidence.EvidencePath("count-thresholds.json"), ct);
        using JsonDocument suites = await DashboardRequestsEvidence.ReadAsync(DashboardRequestsEvidence.EvidencePath("ui-counts.json"), ct);
        await AssertOracleAsync(counts.RootElement, "count-thresholds", 4, ct);
        await AssertOracleAsync(suites.RootElement, "ui-counts", 6, ct);

        await Assert.That(counts.RootElement.EnumerateArray().All(row => row.GetProperty("threshold").GetInt32() > 0)).IsTrue();
        JsonElement provenance = counts.RootElement.EnumerateArray().Single(row =>
            row.GetProperty("class").GetString() == nameof(DashboardRequestsProvenanceTests));
        await Assert.That(provenance.GetProperty("project").GetString()).IsEqualTo("Ghcp.CodecTests");
        await Assert.That(provenance.GetProperty("threshold").GetInt32()).IsEqualTo(2);

        int[] cases = [.. suites.RootElement.EnumerateArray().Select(row => row.GetProperty("cases").GetInt32())];
        await Assert.That(cases.All(count => count > 0)).IsTrue();
        await Assert.That(cases.Sum()).IsEqualTo(41);
        JsonElement browser = suites.RootElement.EnumerateArray().Single(row => row.GetProperty("suite").GetString() == "ui/e2e/dashboard.spec.ts");
        await Assert.That(browser.GetProperty("cases").GetInt32()).IsEqualTo(DashboardRequestsEvidence.Cases.Length);
    }

    private static async Task AssertOracleAsync(JsonElement literal, string name, int count, CancellationToken ct)
    {
        using JsonDocument oracle = await DashboardRequestsEvidence.ReadAsync(
            DashboardRequestsEvidence.EvidencePath("probes", $"{name}.oracle.json"), ct);
        await Assert.That(oracle.RootElement.GetArrayLength()).IsEqualTo(count).Because(name);
        await Assert.That(JsonElement.DeepEquals(literal, oracle.RootElement)).IsTrue().Because(name);
    }
}
