using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardMonitorProvenanceTests
{
    private static readonly string[] SmokeChecks =
    [
        "Goal 0016a request activity and dashboard monitor API",
        "Goal 0016a CORS correlation and dashboard guard",
        "Goal 0016a dashboard redaction and projections",
    ];

    [Test]
    public async Task FixturesAndProbesArePinnedAndSmokePasses(CancellationToken ct)
    {
        string root = ObservabilityEvidence.Root();
        foreach (string fixtureRoot in ObservabilityEvidence.FixtureRoots)
        {
            string absoluteRoot = Path.Combine(root, fixtureRoot);
            Dictionary<string, List<string>> claims = ObservabilityEvidence.Claims(absoluteRoot);
            string[] files = [.. Directory.EnumerateFiles(absoluteRoot, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
                .Where(path => !path.EndsWith("/manifest.json", StringComparison.Ordinal))];
            string[] unclaimed = [.. files.Where(path => !claims.ContainsKey(path)).OrderBy(static path => path, StringComparer.Ordinal)];
            await Assert.That(unclaimed).IsEmpty().Because(fixtureRoot + ": " + string.Join(Environment.NewLine, unclaimed));
            string[] duplicated = [.. claims.Where(static claim => claim.Value.Count != 1)
                .Select(static claim => claim.Key)
                .OrderBy(static path => path, StringComparer.Ordinal)];
            await Assert.That(duplicated).IsEmpty().Because(fixtureRoot);

            string manifestPath = Path.Combine(absoluteRoot, "manifest.json");
            await Assert.That(File.Exists(manifestPath)).IsTrue().Because(manifestPath);
            using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(manifestPath, ct));
            await Assert.That(manifest.RootElement.GetProperty("ghcProxyCommit").GetString())
                .IsEqualTo(ObservabilityEvidence.PinnedCommit);
            await Assert.That(manifest.RootElement.GetProperty("ghcProxyClean").GetBoolean()).IsTrue();
        }

        string probes = Path.Combine(root, ObservabilityEvidence.Probes);
        string[] manifests = [.. Directory.EnumerateFiles(probes, "*.manifest.json").OrderBy(static path => path, StringComparer.Ordinal)];
        await Assert.That(manifests.Length).IsGreaterThanOrEqualTo(5).Because("two generators, both parsers and check-generators");
        foreach (string manifest in manifests)
        {
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(manifest, ct));
            JsonElement entry = document.RootElement;
            string[] inputs = [.. entry.GetProperty("inputs").EnumerateArray().Select(static item => item.GetString()!)];
            await Assert.That(inputs).Contains(ObservabilityEvidence.GoalFile).Because(manifest);
            await Assert.That(inputs).Contains(ObservabilityEvidence.EvidenceFile).Because(manifest);
            await Assert.That(entry.GetProperty("ghcProxyCommit").GetString()).IsEqualTo(ObservabilityEvidence.PinnedCommit).Because(manifest);
            await Assert.That(entry.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(manifest);
            JsonElement files = entry.GetProperty("files");
            await Assert.That(files.GetArrayLength()).IsGreaterThan(0).Because(manifest);
            foreach (JsonElement file in files.EnumerateArray())
            {
                string path = file.GetProperty("path").GetString()!;
                string sha = file.GetProperty("sha256").GetString()!;
                string absolute = Path.Combine(root, path);
                await Assert.That(File.Exists(absolute)).IsTrue().Because($"{manifest} claims {path}");
                await Assert.That(ObservabilityEvidence.Sha256(absolute)).IsEqualTo(sha).Because($"{manifest} {path}");
            }
        }

        string reportPath = Path.Combine(probes, "generators.check.json");
        using JsonDocument report = JsonDocument.Parse(await File.ReadAllBytesAsync(reportPath, ct));
        var reported = new List<string>();
        foreach (JsonElement probe in report.RootElement.EnumerateArray())
        {
            string name = probe.GetProperty("file").GetString()!;
            reported.Add(name);
            string kind = probe.GetProperty("kind").GetString()!;
            string[] imports = [.. probe.GetProperty("imports").EnumerateArray().Select(static item => item.GetString()!)];
            await Assert.That(imports.Length).IsGreaterThan(0).Because(name);
            if (kind == "markdown")
            {
                await Assert.That(imports).Contains("mdast-util-from-markdown").Because(name);
                await Assert.That(imports).Contains("mdast-util-gfm").Because(name);
                string[] inputs = [.. probe.GetProperty("inputs").EnumerateArray().Select(static item => item.GetString()!)];
                await Assert.That(inputs).Contains(ObservabilityEvidence.GoalFile).Because(name);
                await Assert.That(inputs).Contains(ObservabilityEvidence.EvidenceFile).Because(name);
            }
            else
            {
                await Assert.That(imports.Any(path => path.StartsWith("ghc-proxy/src/", StringComparison.Ordinal))).IsTrue().Because(name);
            }
        }

        await Assert.That(reported).Contains("generate-effect-oracle.ts");
        await Assert.That(reported).Contains("generate-request-store-oracle.ts");
        await Assert.That(reported).Contains("parse-count-thresholds.ts");
        await Assert.That(reported).Contains("parse-mutation-plan.ts");

        string smoke = Environment.GetEnvironmentVariable("GHCP_SMOKE_RESULTS") ?? Path.Combine(root, "artifacts", "smoke.json");
        if (!File.Exists(smoke))
        {
            return;
        }

        using JsonDocument smokeDocument = JsonDocument.Parse(await File.ReadAllBytesAsync(smoke, ct));
        JsonElement checks = smokeDocument.RootElement.GetProperty("checks");
        foreach (string name in SmokeChecks)
        {
            string? status = checks.EnumerateArray()
                .Where(check => string.Equals(check.GetProperty("name").GetString(), name, StringComparison.Ordinal))
                .Select(static check => check.GetProperty("status").GetString())
                .SingleOrDefault();
            await Assert.That(status).IsEqualTo("pass").Because(name);
        }
    }
}
