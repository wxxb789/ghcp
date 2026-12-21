using System.Text.Json;
using static Ghcp.CodecTests.TranslationOracleFiles;

namespace Ghcp.CodecTests;

public sealed class CountThresholdsTests
{
    [Test, Timeout(10_000)]
    public async Task ThresholdsMatchContract(CancellationToken ct)
    {
        string root = RepoRoot();
        using JsonDocument literal = FixtureJson.ReadDocument(TranslationEvidenceCases.EvidencePath(root, "count-thresholds.json"));
        using JsonDocument oracle = FixtureJson.ReadDocument(Path.Combine(root, Probes, "count-thresholds.oracle.json"));
        await Assert.That(oracle.RootElement.GetArrayLength()).IsGreaterThan(0);
        await Assert.That(JsonElement.DeepEquals(literal.RootElement, oracle.RootElement)).IsTrue()
            .Because("trx-counts thresholds must match the goal document's filtered-count list entry for entry.");
    }
}
