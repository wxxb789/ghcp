using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CliReleaseThresholdsTests
{
    [Test, Timeout(10_000)]
    public async Task CountThresholdsMatchOracleAndGoalContract(CancellationToken ct)
    {
        string evidence = CliReleaseProvenanceTests.EvidenceDirectory();
        using JsonDocument thresholds = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(evidence, "count-thresholds.json"), ct));
        using JsonDocument oracle = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(evidence, "probes", "count-thresholds.oracle.json"), ct));
        (string Class, int Count, string Project)[] expected =
        [
            (nameof(ClaudeCodeLaunchLineTests), 12, "Ghcp.CodecTests"),
            (nameof(ClaudeCodeShellDetectionTests), 10, "Ghcp.CodecTests"),
            (nameof(ClaudeCodeModelChoiceTests), 6, "Ghcp.CodecTests"),
            (nameof(CliReleaseThresholdsTests), 1, "Ghcp.CodecTests"),
            (nameof(CliReleaseMutationPlanTests), 1, "Ghcp.CodecTests"),
            (nameof(CliReleaseProvenanceTests), 2, "Ghcp.CodecTests"),
            (nameof(CliReleaseMatrixCoverageTests), 1, "Ghcp.CodecTests"),
            ("ClaudeCodeStartTests", 12, "Ghcp.HostTests"),
            ("ReleaseWorkflowTests", 8, "Ghcp.HostTests"),
        ];

        await Assert.That(JsonElement.DeepEquals(thresholds.RootElement, oracle.RootElement)).IsTrue();
        await Assert.That(thresholds.RootElement.GetArrayLength()).IsEqualTo(expected.Length);
        for (int index = 0; index < expected.Length; index++)
        {
            JsonElement row = thresholds.RootElement[index];
            (string testClass, int count, string project) = expected[index];
            await Assert.That(row.GetProperty("class").GetString()).IsEqualTo(testClass);
            await Assert.That(row.GetProperty("threshold").GetInt32()).IsEqualTo(count).Because(testClass);
            await Assert.That(row.GetProperty("project").GetString()).IsEqualTo(project).Because(testClass);
        }
    }
}
