using System.Text.Json;
using Ghcp.Features.DashboardContract;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardContractProvenanceTests
{
    private const string SmokeName = "Goal 0016c dashboard metadata refresh";

    [Test]
    public async Task FixturesProbesSchemasAndSmokeArePinned(CancellationToken ct)
    {
        string root = DashboardContractEvidence.Root();
        foreach (string fixtureRoot in DashboardContractEvidence.FixtureRoots)
        {
            string fixtures = Path.Combine(root, fixtureRoot);
            Dictionary<string, List<string>> claims = DashboardContractEvidence.FileClaims(fixtures);
            string[] files = [.. Directory.EnumerateFiles(fixtures, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
                .Where(path => !path.EndsWith("/manifest.json", StringComparison.Ordinal))
                .OrderBy(static path => path, StringComparer.Ordinal)];
            await Assert.That(files.Length).IsGreaterThan(0).Because(fixtureRoot);
            string[] unclaimed = [.. files.Where(path => !claims.ContainsKey(path))];
            await Assert.That(unclaimed).IsEmpty().Because(string.Join(Environment.NewLine, unclaimed));
            string[] duplicated = [.. files.Where(path => claims[path].Count != 1)];
            await Assert.That(duplicated).IsEmpty().Because(string.Join(Environment.NewLine, duplicated));

            string manifestPath = Path.Combine(fixtures, "manifest.json");
            await Assert.That(File.Exists(manifestPath)).IsTrue().Because(manifestPath);
            using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(manifestPath, ct));
            await Assert.That(manifest.RootElement.GetProperty("ghcProxyCommit").GetString())
                .IsEqualTo(DashboardContractEvidence.PinnedCommit);
            await Assert.That(manifest.RootElement.GetProperty("ghcProxyClean").GetBoolean()).IsTrue();
        }

        string probes = Path.Combine(root, DashboardContractEvidence.Probes);
        string[] manifests = [.. Directory.EnumerateFiles(probes, "*.manifest.json").OrderBy(static path => path, StringComparer.Ordinal)];
        await Assert.That(manifests.Length).IsGreaterThanOrEqualTo(5).Because("two parsers, check-generators, fixtures and schemas");
        foreach (string manifest in manifests)
        {
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(manifest, ct));
            JsonElement entry = document.RootElement;
            string[] inputs = [.. entry.GetProperty("inputs").EnumerateArray().Select(static item => item.GetString()!)];
            await Assert.That(inputs).Contains(DashboardContractEvidence.GoalFile).Because(Path.GetFileName(manifest));
            await Assert.That(inputs).Contains(DashboardContractEvidence.EvidenceFile).Because(Path.GetFileName(manifest));
            await Assert.That(entry.GetProperty("ghcProxyCommit").GetString())
                .IsEqualTo(DashboardContractEvidence.PinnedCommit).Because(Path.GetFileName(manifest));
            await Assert.That(entry.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(Path.GetFileName(manifest));
            JsonElement claimed = entry.GetProperty("files");
            await Assert.That(claimed.GetArrayLength()).IsGreaterThan(0).Because(Path.GetFileName(manifest));
            foreach (JsonElement file in claimed.EnumerateArray())
            {
                string path = file.GetProperty("path").GetString()!;
                string sha256 = file.GetProperty("sha256").GetString()!;
                string absolute = Path.Combine(root, path);
                await Assert.That(File.Exists(absolute)).IsTrue().Because($"{manifest} claims {path}");
                await Assert.That(DashboardContractEvidence.Sha256(absolute)).IsEqualTo(sha256).Because($"{manifest} {path}");
            }
        }

        string schemasManifestPath = Path.Combine(probes, "schemas.manifest.json");
        using (JsonDocument schemasManifest = JsonDocument.Parse(await File.ReadAllBytesAsync(schemasManifestPath, ct)))
        {
            JsonElement entry = schemasManifest.RootElement;
            await Assert.That(entry.GetProperty("ghcProxyCommit").GetString())
                .IsEqualTo(DashboardContractEvidence.PinnedCommit);
            await Assert.That(entry.GetProperty("ghcProxyClean").GetBoolean()).IsTrue();
            // 0016c froze its own ten-schema manifest; 0020 adds dashboard-m365 outside this record.
            string[] expectedFiles = DashboardContractEvidence.Schemas;
            string[] claimedFiles = [.. entry.GetProperty("files").EnumerateArray().Select(static item => item.GetProperty("path").GetString()!)];
            await Assert.That(claimedFiles.Length).IsEqualTo(10);
            await Assert.That(claimedFiles.OrderBy(static path => path, StringComparer.Ordinal)
                .SequenceEqual(expectedFiles.OrderBy(static path => path, StringComparer.Ordinal))).IsTrue();
            foreach (JsonElement file in entry.GetProperty("files").EnumerateArray())
            {
                string path = file.GetProperty("path").GetString()!;
                string sha256 = file.GetProperty("sha256").GetString()!;
                string absolute = Path.Combine(root, path);
                await Assert.That(File.Exists(absolute)).IsTrue().Because(path);
                await Assert.That(DashboardContractEvidence.Sha256(absolute)).IsEqualTo(sha256).Because(path);
            }
        }

        using (JsonDocument report = JsonDocument.Parse(
            await File.ReadAllBytesAsync(Path.Combine(probes, "generators.check.json"), ct)))
        {
            var reported = new List<string>();
            foreach (JsonElement probe in report.RootElement.EnumerateArray())
            {
                string name = probe.GetProperty("file").GetString()!;
                reported.Add(name);
                string kind = probe.GetProperty("kind").GetString()!;
                string[] imports = [.. probe.GetProperty("imports").EnumerateArray().Select(static item => item.GetString()!)];
                await Assert.That(kind).IsEqualTo("markdown").Because(name);
                await Assert.That(imports).Contains("mdast-util-from-markdown").Because(name);
                await Assert.That(imports).Contains("mdast-util-gfm").Because(name);
                string[] inputs = [.. probe.GetProperty("inputs").EnumerateArray().Select(static item => item.GetString()!)];
                await Assert.That(inputs).Contains(DashboardContractEvidence.GoalFile).Because(name);
                await Assert.That(inputs).Contains(DashboardContractEvidence.EvidenceFile).Because(name);
            }

            await Assert.That(reported).Contains("parse-count-thresholds.ts");
            await Assert.That(reported).Contains("parse-mutation-plan.ts");
        }

        string smoke = Environment.GetEnvironmentVariable("GHCP_SMOKE_RESULTS") ?? Path.Combine(root, "artifacts", "smoke.json");
        if (!File.Exists(smoke))
        {
            return;
        }

        using JsonDocument smokeDocument = JsonDocument.Parse(await File.ReadAllBytesAsync(smoke, ct));
        JsonElement checks = smokeDocument.RootElement.GetProperty("checks");
        string? status = checks.EnumerateArray()
            .Where(check => string.Equals(check.GetProperty("name").GetString(), SmokeName, StringComparison.Ordinal))
            .Select(static check => check.GetProperty("status").GetString())
            .SingleOrDefault();
        await Assert.That(status).IsEqualTo("pass").Because(SmokeName);
    }
}
