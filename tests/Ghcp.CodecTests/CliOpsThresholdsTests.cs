using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CliOpsThresholdsTests
{
    [Test, Timeout(10_000)]
    public async Task CountThresholdsMatchOracleAndGoalContract(CancellationToken ct)
    {
        string evidence = CliOpsProvenanceTests.EvidenceDirectory();
        using JsonDocument thresholds = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(evidence, "count-thresholds.json"), ct));
        using JsonDocument oracle = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(evidence, "probes", "count-thresholds.oracle.json"), ct));
        (string Class, int Count)[] expected =
        [
            (nameof(FailedPayloadDumpTests), 14),
            (nameof(SelfcheckProbeContractTests), 12),
            (nameof(CliSchemaContractTests), 8),
            (nameof(CliOpsThresholdsTests), 1),
            (nameof(CliOpsMutationPlanTests), 1),
            (nameof(CliOpsProvenanceTests), 2),
            (nameof(CliOpsMatrixCoverageTests), 2),
            ("DebugCommandTests", 14),
            ("SelfcheckCommandTests", 11),
            ("FailedPayloadDumpRouteTests", 14),
        ];

        await Assert.That(JsonElement.DeepEquals(thresholds.RootElement, oracle.RootElement)).IsTrue();
        await Assert.That(thresholds.RootElement.GetArrayLength()).IsEqualTo(expected.Length);
        for (int index = 0; index < expected.Length; index++)
        {
            JsonElement row = thresholds.RootElement[index];
            (string testClass, int count) = expected[index];
            await Assert.That(row.GetProperty("class").GetString()).IsEqualTo(testClass);
            await Assert.That(row.GetProperty("threshold").GetInt32()).IsEqualTo(count).Because(testClass);
            await Assert.That(row.GetProperty("project").GetString())
                .IsEqualTo(index < 7 ? "Ghcp.CodecTests" : "Ghcp.HostTests").Because(testClass);
        }
    }
}
