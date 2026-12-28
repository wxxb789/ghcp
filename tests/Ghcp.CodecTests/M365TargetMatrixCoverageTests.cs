using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class M365TargetMatrixCoverageTests
{
    [Test, Timeout(10_000)]
    public async Task SurfacesMatchThresholdsAndSmoke(CancellationToken ct)
    {
        using JsonDocument scope = JsonDocument.Parse(
            await File.ReadAllBytesAsync(M365TargetEvidence.FixturePath("scope-coverage.json"), ct));
        using JsonDocument thresholds = JsonDocument.Parse(
            await File.ReadAllBytesAsync(M365TargetEvidence.EvidencePath("count-thresholds.json"), ct));
        using JsonDocument smoke = JsonDocument.Parse(
            await File.ReadAllBytesAsync(M365TargetEvidence.EvidencePath("smoke-expected.json"), ct));

        var names = thresholds.RootElement.EnumerateArray()
            .Select(static entry => entry.GetProperty("class").GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        var smokeNames = smoke.RootElement.GetProperty("nonWindows").EnumerateArray()
            .Select(static entry => entry.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        string[] expectedSurfaces = ["S1", "S2", "S3", "S4", "S5", "S6", "S7", "S8", "S10"];
        JsonElement surfaces = scope.RootElement.GetProperty("surfaces");
        await Assert.That(surfaces.GetArrayLength()).IsEqualTo(expectedSurfaces.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement surface in surfaces.EnumerateArray())
        {
            string id = surface.GetProperty("surface").GetString()!;
            await Assert.That(seen.Add(id)).IsTrue().Because($"duplicate surface {id}");
            await Assert.That(expectedSurfaces).Contains(id);
            string[] entries = [.. surface.GetProperty("coverage").EnumerateArray().Select(static item => item.GetString()!)];
            await Assert.That(entries.Length).IsGreaterThan(0).Because(id);
            foreach (string entry in entries)
            {
                string subject = entry.Split('.')[0];
                bool covered = smokeNames.Contains(entry) || names.Contains(subject);
                await Assert.That(covered).IsTrue().Because($"{id}: {entry}");
            }
        }

        await Assert.That(seen.SetEquals(expectedSurfaces)).IsTrue();
        int codec = thresholds.RootElement.EnumerateArray()
            .Where(static entry => entry.GetProperty("project").GetString() == "Ghcp.CodecTests")
            .Sum(static entry => entry.GetProperty("threshold").GetInt32());
        int host = thresholds.RootElement.EnumerateArray()
            .Where(static entry => entry.GetProperty("project").GetString() == "Ghcp.HostTests")
            .Sum(static entry => entry.GetProperty("threshold").GetInt32());
        await Assert.That(codec).IsEqualTo(92);
        await Assert.That(host).IsEqualTo(76);
        await Assert.That(codec + host).IsEqualTo(168);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DesignRowsMatchGoal(CancellationToken ct)
    {
        string root = M365TargetEvidence.Root();
        string parity = await File.ReadAllTextAsync(Path.Combine(root, "docs", "design", "parity-matrix.md"), ct);
        string design = await File.ReadAllTextAsync(Path.Combine(root, "docs", "design.md"), ct);
        string sliceMap = await File.ReadAllTextAsync(Path.Combine(root, "docs", "design", "slice-map.md"), ct);
        string canonical = await File.ReadAllTextAsync(Path.Combine(root, "docs", "design", "canonical-ir.md"), ct);
        string goal = await File.ReadAllTextAsync(Path.Combine(root, M365TargetEvidence.GoalFile), ct);

        await Assert.That(parity).Contains("m365-auth-backends-validation");
        await Assert.That(parity).DoesNotContain("m365-routing-pending");
        await Assert.That(parity).Contains("0019b");
        await Assert.That(design).Contains("0019b");
        await Assert.That(sliceMap).Contains("M365Target");
        await Assert.That(sliceMap).Contains("M365TargetGate");
        await Assert.That(sliceMap).Contains("M365Headers");
        await Assert.That(canonical).Contains("2026-10-16");
        await Assert.That(canonical).Contains("probe deferred");
        await Assert.That(goal.StartsWith("# 0019b", StringComparison.Ordinal)).IsTrue();
        await Assert.That(goal).Contains("Status: Done");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
