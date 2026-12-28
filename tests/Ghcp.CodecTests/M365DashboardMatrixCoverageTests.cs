using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class M365DashboardMatrixCoverageTests
{
    [Test]
    public async Task ScopeSurfacesMatchContract(CancellationToken ct)
    {
        using JsonDocument scope = JsonDocument.Parse(
            await File.ReadAllBytesAsync(M365DashboardEvidence.FixturePath("scope-coverage.json"), ct));
        using JsonDocument thresholds = JsonDocument.Parse(
            await File.ReadAllBytesAsync(M365DashboardEvidence.EvidencePath("count-thresholds.json"), ct));
        using JsonDocument smoke = JsonDocument.Parse(
            await File.ReadAllBytesAsync(M365DashboardEvidence.EvidencePath("smoke-expected.json"), ct));
        string planPath = Path.Combine(
            M365DashboardEvidence.Root(),
            M365DashboardEvidence.Probes,
            "mutation-plan.json");
        using JsonDocument plan = JsonDocument.Parse(await File.ReadAllBytesAsync(planPath, ct));

        var classes = thresholds.RootElement.EnumerateArray()
            .Select(static entry => entry.GetProperty("class").GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        var smokeNames = smoke.RootElement.GetProperty("checks").EnumerateArray()
            .Select(static entry => entry.GetProperty("name").GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        var mutationIds = plan.RootElement.EnumerateArray()
            .Select(static entry => entry.GetProperty("id").GetString()!)
            .ToHashSet(StringComparer.Ordinal);

        string[] expectedSurfaces = ["F1", "F2", "F3"];
        JsonElement surfaces = scope.RootElement.GetProperty("surfaces");
        await Assert.That(surfaces.GetArrayLength()).IsEqualTo(expectedSurfaces.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var coveredClasses = new HashSet<string>(StringComparer.Ordinal);
        var coveredSmoke = new HashSet<string>(StringComparer.Ordinal);
        var coveredMutations = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement surface in surfaces.EnumerateArray())
        {
            string id = surface.GetProperty("surface").GetString()!;
            await Assert.That(seen.Add(id)).IsTrue().Because($"duplicate surface {id}");
            await Assert.That(expectedSurfaces).Contains(id);
            string[] entries = [.. surface.GetProperty("coverage").EnumerateArray().Select(static item => item.GetString()!)];
            await Assert.That(entries.Length).IsGreaterThan(0).Because(id);
            foreach (string entry in entries)
            {
                if (entry.StartsWith("class:", StringComparison.Ordinal))
                {
                    string name = entry["class:".Length..];
                    await Assert.That(classes).Contains(name).Because($"{id}: {entry}");
                    coveredClasses.Add(name);
                }
                else if (entry.StartsWith("smoke:", StringComparison.Ordinal))
                {
                    string name = entry["smoke:".Length..];
                    await Assert.That(smokeNames).Contains(name).Because($"{id}: {entry}");
                    coveredSmoke.Add(name);
                }
                else if (entry.StartsWith("mutation:", StringComparison.Ordinal))
                {
                    string name = entry["mutation:".Length..];
                    await Assert.That(mutationIds).Contains(name).Because($"{id}: {entry}");
                    coveredMutations.Add(name);
                }
                else
                {
                    await Assert.That(false).IsTrue().Because($"{id}: unknown coverage entry {entry}");
                }
            }
        }

        await Assert.That(seen.SetEquals(expectedSurfaces)).IsTrue();
        await Assert.That(coveredClasses.SetEquals(classes)).IsTrue()
            .Because("every count-threshold class must be referenced");
        await Assert.That(coveredSmoke.SetEquals(smokeNames)).IsTrue()
            .Because("every smoke check must be referenced");
        await Assert.That(coveredMutations.SetEquals(mutationIds)).IsTrue()
            .Because("every mutation must be referenced");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
