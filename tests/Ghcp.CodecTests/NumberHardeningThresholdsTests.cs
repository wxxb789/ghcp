using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The committed `count-thresholds.json` the CI capture step reads must equal, entry for entry, the
/// R-COUNTS literals this goal file declares, as extracted by the goal's own Markdown parser.
/// </summary>
public sealed class NumberHardeningThresholdsTests
{
    [Test, Timeout(10_000)]
    public async Task CommittedThresholdsMatchTheGoalLiterals(CancellationToken ct)
    {
        using JsonDocument oracle = NumberHardeningFiles.Read(
            $"{NumberHardeningFiles.ProbeRoot}/count-thresholds.oracle.json");
        using JsonDocument committed = NumberHardeningFiles.Read(
            $"{NumberHardeningFiles.EvidenceRoot}/count-thresholds.json");

        JsonElement[] expected = Rows(oracle.RootElement);
        JsonElement[] actual = Rows(committed.RootElement);
        await Assert.That(actual.Length).IsEqualTo(expected.Length);
        for (int index = 0; index < expected.Length; index++)
        {
            await Assert.That(actual[index].GetProperty("class").GetString())
                .IsEqualTo(expected[index].GetProperty("class").GetString())
                .Because($"threshold row {index}");
            await Assert.That(actual[index].GetProperty("project").GetString())
                .IsEqualTo(expected[index].GetProperty("project").GetString())
                .Because($"threshold row {index}");
            await Assert.That(actual[index].GetProperty("threshold").GetInt32())
                .IsEqualTo(expected[index].GetProperty("threshold").GetInt32())
                .Because($"threshold row {index}");
        }

        await Assert.That(expected.Length).IsEqualTo(9);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static JsonElement[] Rows(JsonElement root) =>
        [.. root.EnumerateArray()];
}
