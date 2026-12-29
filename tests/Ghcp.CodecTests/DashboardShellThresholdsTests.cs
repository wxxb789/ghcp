using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardShellThresholdsTests
{
    [Test]
    public async Task ThresholdsMatchParsedEvidenceInOrder(CancellationToken ct)
    {
        using JsonDocument counts = await DashboardShellEvidence.ReadAsync(DashboardShellEvidence.EvidencePath("count-thresholds.json"), ct);
        using JsonDocument suites = await DashboardShellEvidence.ReadAsync(DashboardShellEvidence.EvidencePath("ui-counts.json"), ct);
        await AssertOracleAsync(counts.RootElement, "count-thresholds", 9, ct);
        await AssertOracleAsync(suites.RootElement, "ui-counts", 15, ct);

        await Assert.That(counts.RootElement.EnumerateArray().All(row => row.GetProperty("threshold").GetInt32() > 0))
            .IsTrue();
        JsonElement provenance = counts.RootElement.EnumerateArray().Single(row =>
            row.GetProperty("class").GetString() == nameof(DashboardShellProvenanceTests));
        await Assert.That(provenance.GetProperty("project").GetString()).IsEqualTo("Ghcp.CodecTests");
        await Assert.That(provenance.GetProperty("threshold").GetInt32()).IsEqualTo(2);

        int[] cases = [.. suites.RootElement.EnumerateArray().Select(row => row.GetProperty("cases").GetInt32())];
        await Assert.That(cases.All(count => count > 0)).IsTrue();
        await Assert.That(cases.Sum()).IsEqualTo(102);
        string root = DashboardShellEvidence.Root();
        string[] types = await File.ReadAllLinesAsync(Path.Combine(root, DashboardShellEvidence.GeneratedTypeScript), ct);
        foreach ((string stem, string name) in DashboardShellEvidence.SchemaTypes)
        {
            await Assert.That(File.Exists(Path.Combine(root, DashboardShellEvidence.SchemaRoot, $"{stem}.schema.json")))
                .IsTrue().Because(stem);
            await Assert.That(types.Contains($"export interface {name} {{", StringComparer.Ordinal)).IsTrue().Because(name);
        }
    }

    private static async Task AssertOracleAsync(JsonElement literal, string name, int count, CancellationToken ct)
    {
        using JsonDocument oracle = await DashboardShellEvidence.ReadAsync(
            DashboardShellEvidence.EvidencePath("probes", $"{name}.oracle.json"), ct);
        await Assert.That(oracle.RootElement.GetArrayLength()).IsEqualTo(count).Because(name);
        await Assert.That(JsonElement.DeepEquals(literal, oracle.RootElement)).IsTrue().Because(name);
    }
}
