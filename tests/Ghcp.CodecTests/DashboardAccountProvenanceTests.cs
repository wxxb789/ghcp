using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardAccountProvenanceTests
{
    private static readonly string[] SmokeChecks =
    [
        "Goal 0016b account API mutations",
        "Goal 0016b dashboard device-auth session",
    ];

    [Test]
    public async Task FixturesAndProbesArePinnedAndSmokePasses(CancellationToken ct)
    {
        string root = DashboardAccountEvidence.Root();
        string fixtures = Path.Combine(root, DashboardAccountEvidence.FixtureRoot);
        Dictionary<string, List<string>> claims = DashboardAccountEvidence.Claims(fixtures);
        string[] files = [.. Directory.EnumerateFiles(fixtures, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !path.EndsWith("/manifest.json", StringComparison.Ordinal))];
        string[] unclaimed = [.. files.Where(path => !claims.ContainsKey(path)).OrderBy(static path => path, StringComparer.Ordinal)];
        await Assert.That(unclaimed).IsEmpty().Because(string.Join(Environment.NewLine, unclaimed));
        string[] duplicated = [.. claims.Where(static claim => claim.Value.Count != 1)
            .Select(static claim => claim.Key)
            .OrderBy(static path => path, StringComparer.Ordinal)];
        await Assert.That(duplicated).IsEmpty().Because(string.Join(Environment.NewLine, duplicated));

        string manifestPath = Path.Combine(fixtures, "manifest.json");
        await Assert.That(File.Exists(manifestPath)).IsTrue().Because(manifestPath);
        using JsonDocument fixtureManifest = JsonDocument.Parse(await File.ReadAllBytesAsync(manifestPath, ct));
        await Assert.That(fixtureManifest.RootElement.GetProperty("ghcProxyCommit").GetString())
            .IsEqualTo(DashboardAccountEvidence.PinnedCommit);
        await Assert.That(fixtureManifest.RootElement.GetProperty("ghcProxyClean").GetBoolean()).IsTrue();

        string probes = Path.Combine(root, DashboardAccountEvidence.Probes);
        string[] manifests = [.. Directory.EnumerateFiles(probes, "*.manifest.json").OrderBy(static path => path, StringComparer.Ordinal)];
        await Assert.That(manifests.Length).IsGreaterThanOrEqualTo(3).Because("both parsers and check-generators");
        foreach (string manifest in manifests)
        {
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(manifest, ct));
            JsonElement entry = document.RootElement;
            string[] inputs = [.. entry.GetProperty("inputs").EnumerateArray().Select(static item => item.GetString()!)];
            await Assert.That(inputs).Contains(DashboardAccountEvidence.GoalFile).Because(manifest);
            await Assert.That(inputs).Contains(DashboardAccountEvidence.EvidenceFile).Because(manifest);
            await Assert.That(entry.GetProperty("ghcProxyCommit").GetString())
                .IsEqualTo(DashboardAccountEvidence.PinnedCommit).Because(manifest);
            await Assert.That(entry.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(manifest);
            JsonElement claimed = entry.GetProperty("files");
            await Assert.That(claimed.GetArrayLength()).IsGreaterThan(0).Because(manifest);
            foreach (JsonElement file in claimed.EnumerateArray())
            {
                string path = file.GetProperty("path").GetString()!;
                string sha256 = file.GetProperty("sha256").GetString()!;
                string absolute = Path.Combine(root, path);
                await Assert.That(File.Exists(absolute)).IsTrue().Because($"{manifest} claims {path}");
                await Assert.That(DashboardAccountEvidence.Sha256(absolute)).IsEqualTo(sha256).Because($"{manifest} {path}");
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
                await Assert.That(inputs).Contains(DashboardAccountEvidence.GoalFile).Because(name);
                await Assert.That(inputs).Contains(DashboardAccountEvidence.EvidenceFile).Because(name);
            }
        }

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
