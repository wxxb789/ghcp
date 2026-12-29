using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardShellMutationPlanTests
{
    [Test]
    public async Task MutationPlanNamesRealCoordinatesAndUncommittedProofs(CancellationToken ct)
    {
        const string host = "Ghcp.HostTests.DashboardShellRouteTests.";
        const string variants = "AssetsServeIdentityBrotliAndGzipVariants";
        const string csp = "ShellServesEmbeddedHtmlWithCspAndBaseHeaders";
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["s01"] = host + variants,
            ["s02"] = host + csp,
            ["s03"] = $"Ghcp.CodecTests.{nameof(DashboardAssetIndexTests)}.{nameof(DashboardAssetIndexTests.ManifestHashMismatchFails)}",
            ["s04"] = "harness:ui-contract.drift",
            ["s05"] = $"Ghcp.CodecTests.{nameof(StartupBannerTests)}.{nameof(StartupBannerTests.ColouredBannerMatchesConsolaBytes)}",
        };

        using JsonDocument document = await DashboardShellEvidence.ReadAsync(
            DashboardShellEvidence.EvidencePath("probes", "mutation-plan.json"), ct);
        await Assert.That(document.RootElement.GetProperty("schema").GetInt32()).IsEqualTo(2);
        JsonElement entries = document.RootElement.GetProperty("entries");
        await Assert.That(entries.GetArrayLength()).IsEqualTo(expected.Count);
        string root = DashboardShellEvidence.Root();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString()!;
            await Assert.That(seen.Add(id)).IsTrue().Because($"duplicate {id}");
            await Assert.That(entry.GetProperty("test").GetString()).IsEqualTo(expected[id]).Because(id);
            foreach (string field in new[] { "red", "green", "result" })
            {
                await Assert.That(entry.GetProperty(field).GetString()).IsEqualTo("not run").Because($"{id} {field}");
            }

            string file = entry.GetProperty("file").GetString()!;
            string absolute = Path.GetFullPath(file, root);
            await Assert.That(Path.GetRelativePath(root, absolute).Replace('\\', '/')).IsEqualTo(file).Because(id);
            await Assert.That(file.StartsWith("../", StringComparison.Ordinal)).IsFalse().Because(id);
            await Assert.That(File.Exists(absolute)).IsTrue().Because(file);
            int line = entry.GetProperty("line").GetInt32();
            await Assert.That(line).IsGreaterThan(0).Because(id);
            await Assert.That(File.ReadLines(absolute).Take(line).Count()).IsEqualTo(line).Because($"{id}: {file}:{line}");
        }

        await Assert.That(await DashboardShellEvidence.HostProofExistsAsync("DashboardShellRouteTests", variants, ct)).IsTrue().Because("s01");
        await Assert.That(await DashboardShellEvidence.HostProofExistsAsync("DashboardShellRouteTests", csp, ct)).IsTrue().Because("s02");
    }
}
