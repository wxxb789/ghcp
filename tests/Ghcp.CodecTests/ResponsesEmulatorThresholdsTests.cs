using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ResponsesEmulatorThresholdsTests
{
    [Test, Timeout(10_000)]
    public async Task ThresholdsMatchContract(CancellationToken ct)
    {
        using JsonDocument committed = JsonDocument.Parse(await File.ReadAllBytesAsync(
            ResponsesEmulatorEvidence.FilePath(ResponsesEmulatorEvidence.EvidenceRoot + "/count-thresholds.json"), ct));
        using JsonDocument oracle = JsonDocument.Parse(await File.ReadAllBytesAsync(
            ResponsesEmulatorEvidence.FilePath(ResponsesEmulatorEvidence.ProbesRoot + "/count-thresholds.oracle.json"), ct));
        await Assert.That(ResponsesEmulatorFixture.Canonical(JsonNode.Parse(committed.RootElement.GetRawText())))
            .IsEqualTo(ResponsesEmulatorFixture.Canonical(JsonNode.Parse(oracle.RootElement.GetRawText())));

        var rows = committed.RootElement.EnumerateArray()
            .Select(static row => (
                Class: row.GetProperty("class").GetString()!,
                Project: row.GetProperty("project").GetString()!,
                Threshold: row.GetProperty("threshold").GetInt32()))
            .ToList();
        await Assert.That(rows.Count).IsEqualTo(12);
        await Assert.That(rows.Sum(static row => row.Project == "Ghcp.CodecTests" ? row.Threshold : 0)).IsEqualTo(95);
        await Assert.That(rows.Sum(static row => row.Project == "Ghcp.HostTests" ? row.Threshold : 0)).IsEqualTo(26);
        await Assert.That(rows.Sum(static row => row.Threshold)).IsEqualTo(121);
        await Assert.That(rows.Select(static row => row.Class).Distinct().Count()).IsEqualTo(12);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
