using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CrossWireOverloadThresholdsTests
{
    [Test, Timeout(10_000)]
    public async Task ThresholdsMatchContract(CancellationToken ct)
    {
        string committed = await File.ReadAllTextAsync(
            CrossWireFallbackEvidence.FilePath(CrossWireFallbackEvidence.EvidenceRoot + "/count-thresholds.json"),
            ct);
        string oracle = await File.ReadAllTextAsync(
            CrossWireFallbackEvidence.FilePath(CrossWireFallbackEvidence.ProbesRoot + "/count-thresholds.oracle.json"),
            ct);
        await Assert.That(FixtureJson.CanonicalEqual(committed, oracle)).IsTrue().Because("thresholds drifted");

        using JsonDocument document = JsonDocument.Parse(committed);
        await Assert.That(document.RootElement.GetArrayLength()).IsEqualTo(7);
        int codecCases = 0;
        int hostCases = 0;
        foreach (JsonElement entry in document.RootElement.EnumerateArray())
        {
            string name = entry.GetProperty("class").GetString()!;
            string project = entry.GetProperty("project").GetString()!;
            int threshold = entry.GetProperty("threshold").GetInt32();
            await Assert.That(name).IsNotEmpty();
            await Assert.That(project).IsNotEmpty();
            await Assert.That(threshold).IsGreaterThan(0);
            if (project == "Ghcp.CodecTests")
            {
                codecCases += threshold;
            }
            else if (project == "Ghcp.HostTests")
            {
                hostCases += threshold;
            }
        }

        await Assert.That(codecCases).IsEqualTo(21);
        await Assert.That(hostCases).IsEqualTo(12);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
