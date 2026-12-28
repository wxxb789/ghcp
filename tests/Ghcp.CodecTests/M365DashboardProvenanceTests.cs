using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class M365DashboardProvenanceTests
{
    [Test]
    public async Task FixtureAndProbeManifestsClaimEveryFile(CancellationToken ct)
    {
        string root = M365DashboardEvidence.Root();
        string fixtures = Path.Combine(root, M365DashboardEvidence.Fixtures);
        Dictionary<string, List<string>> claims = M365DashboardEvidence.Claims(fixtures);

        string[] unclaimed = Directory
            .EnumerateFiles(fixtures, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !path.EndsWith("/manifest.json", StringComparison.Ordinal))
            .Where(path => !claims.ContainsKey(path))
            .OrderBy(static path => path, StringComparer.Ordinal)
            .ToArray();
        await Assert.That(unclaimed).IsEmpty().Because(string.Join(Environment.NewLine, unclaimed));

        string[] duplicated = claims.Where(static claim => claim.Value.Count != 1)
            .Select(static claim => claim.Key)
            .OrderBy(static path => path, StringComparer.Ordinal)
            .ToArray();
        await Assert.That(duplicated).IsEmpty().Because(string.Join(Environment.NewLine, duplicated));

        using JsonDocument fixtureManifest = JsonDocument.Parse(
            await File.ReadAllBytesAsync(Path.Combine(fixtures, "manifest.json"), ct));
        await Assert.That(fixtureManifest.RootElement.GetProperty("ghcProxyCommit").GetString())
            .IsEqualTo(M365DashboardEvidence.PinnedCommit);
        await Assert.That(fixtureManifest.RootElement.GetProperty("ghcProxyClean").GetBoolean()).IsTrue();

        string probes = Path.Combine(root, M365DashboardEvidence.Probes);
        string[] manifests = [.. Directory.EnumerateFiles(probes, "*.manifest.json").OrderBy(static path => path, StringComparer.Ordinal)];
        await Assert.That(manifests.Length).IsGreaterThanOrEqualTo(4).Because("both parsers, check-generators and fixtures");
        foreach (string manifest in manifests)
        {
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(manifest, ct));
            JsonElement entry = document.RootElement;
            string[] inputs = [.. entry.GetProperty("inputs").EnumerateArray().Select(static item => item.GetString()!)];
            await Assert.That(inputs).Contains(M365DashboardEvidence.GoalFile).Because(manifest);
            await Assert.That(inputs).Contains(M365DashboardEvidence.EvidenceFile).Because(manifest);
            await Assert.That(entry.GetProperty("ghcProxyCommit").GetString())
                .IsEqualTo(M365DashboardEvidence.PinnedCommit).Because(manifest);
            await Assert.That(entry.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(manifest);
            JsonElement files = entry.GetProperty("files");
            await Assert.That(files.GetArrayLength()).IsGreaterThan(0).Because(manifest);
            foreach (JsonElement file in files.EnumerateArray())
            {
                string path = file.GetProperty("path").GetString()!;
                string sha256 = file.GetProperty("sha256").GetString()!;
                string absolute = Path.Combine(root, path);
                await Assert.That(File.Exists(absolute)).IsTrue().Because($"{manifest} claims {path}");
                await Assert.That(M365DashboardEvidence.Sha256(absolute)).IsEqualTo(sha256).Because($"{manifest} {path}");
            }
        }

        var probeClaims = new HashSet<string>(StringComparer.Ordinal);
        foreach (string manifest in manifests)
        {
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(manifest, ct));
            foreach (JsonElement file in document.RootElement.GetProperty("files").EnumerateArray())
            {
                probeClaims.Add(file.GetProperty("path").GetString()!);
            }
        }

        string[] unclaimedProbeOutputs = Directory
            .EnumerateFiles(probes, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !path.EndsWith(".ts", StringComparison.Ordinal))
            .Where(path => !path.EndsWith(".manifest.json", StringComparison.Ordinal))
            .Where(path => !probeClaims.Contains(path))
            .OrderBy(static path => path, StringComparer.Ordinal)
            .ToArray();
        await Assert.That(unclaimedProbeOutputs).IsEmpty().Because(string.Join(Environment.NewLine, unclaimedProbeOutputs));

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
                await Assert.That(inputs).Contains(M365DashboardEvidence.GoalFile).Because(name);
                await Assert.That(inputs).Contains(M365DashboardEvidence.EvidenceFile).Because(name);
            }
        }

        await Assert.That(reported).Contains("parse-count-thresholds.ts");
        await Assert.That(reported).Contains("parse-mutation-plan.ts");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task SmokeChecks(CancellationToken ct)
    {
        using JsonDocument expected = JsonDocument.Parse(
            await File.ReadAllBytesAsync(M365DashboardEvidence.EvidencePath("smoke-expected.json"), ct));
        JsonElement checks = expected.RootElement.GetProperty("checks");
        await Assert.That(checks.GetArrayLength()).IsGreaterThan(0);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement check in checks.EnumerateArray())
        {
            string name = check.GetProperty("name").GetString()!;
            string[] rids = [.. check.GetProperty("rids").EnumerateArray().Select(static item => item.GetString()!)];
            await Assert.That(names.Add(name)).IsTrue().Because($"duplicate smoke name {name}");
            await Assert.That(rids).Contains("win-x64");
            await Assert.That(rids).Contains("linux-x64");
            await Assert.That(rids).Contains("osx-arm64");
        }

        await Assert.That(names).Contains("Goal 0019c m365 dashboard unregistered");

        string smoke = Environment.GetEnvironmentVariable("GHCP_SMOKE_RESULTS")
            ?? Path.Combine(M365DashboardEvidence.Root(), "artifacts", "smoke.json");
        if (!File.Exists(smoke))
        {
            return;
        }

        using JsonDocument smokeDocument = JsonDocument.Parse(await File.ReadAllBytesAsync(smoke, ct));
        string rid = smokeDocument.RootElement.GetProperty("rid").GetString()!;
        JsonElement smokeChecks = smokeDocument.RootElement.GetProperty("checks");
        foreach (JsonElement check in checks.EnumerateArray())
        {
            string name = check.GetProperty("name").GetString()!;
            string[] rids = [.. check.GetProperty("rids").EnumerateArray().Select(static item => item.GetString()!)];
            if (!rids.Contains(rid, StringComparer.Ordinal))
            {
                continue;
            }

            string? status = smokeChecks.EnumerateArray()
                .Where(item => string.Equals(item.GetProperty("name").GetString(), name, StringComparison.Ordinal))
                .Select(static item => item.GetProperty("status").GetString())
                .SingleOrDefault();
            await Assert.That(status).IsEqualTo("pass").Because($"{rid} {name}");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
