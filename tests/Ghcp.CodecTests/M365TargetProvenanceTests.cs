using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class M365TargetProvenanceTests
{
    [Test, Timeout(10_000)]
    public async Task FixtureAndProbeManifestsClaimEveryFile(CancellationToken ct)
    {
        string root = M365TargetEvidence.Root();
        string fixtures = Path.Combine(root, M365TargetEvidence.Fixtures);
        Dictionary<string, List<string>> claims = M365TargetEvidence.Claims(fixtures);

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
            .IsEqualTo(M365TargetEvidence.PinnedCommit);
        await Assert.That(fixtureManifest.RootElement.GetProperty("ghcProxyClean").GetBoolean()).IsTrue();

        string probes = Path.Combine(root, M365TargetEvidence.Probes);
        string[] manifests = [.. Directory.EnumerateFiles(probes, "*.manifest.json").OrderBy(static path => path, StringComparer.Ordinal)];
        await Assert.That(manifests.Length).IsGreaterThanOrEqualTo(4).Because("generator, both parsers and check-generators");
        foreach (string manifest in manifests)
        {
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(manifest, ct));
            JsonElement entry = document.RootElement;
            string[] inputs = [.. entry.GetProperty("inputs").EnumerateArray().Select(static item => item.GetString()!)];
            await Assert.That(inputs).Contains(M365TargetEvidence.GoalFile).Because(manifest);
            await Assert.That(inputs).Contains(M365TargetEvidence.EvidenceFile).Because(manifest);
            await Assert.That(entry.GetProperty("ghcProxyCommit").GetString())
                .IsEqualTo(M365TargetEvidence.PinnedCommit).Because(manifest);
            await Assert.That(entry.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(manifest);
            JsonElement files = entry.GetProperty("files");
            await Assert.That(files.GetArrayLength()).IsGreaterThan(0).Because(manifest);
            foreach (JsonElement file in files.EnumerateArray())
            {
                string path = file.GetProperty("path").GetString()!;
                string sha256 = file.GetProperty("sha256").GetString()!;
                string absolute = Path.Combine(root, path);
                await Assert.That(File.Exists(absolute)).IsTrue().Because($"{manifest} claims {path}");
                await Assert.That(M365TargetEvidence.Sha256(absolute)).IsEqualTo(sha256).Because($"{manifest} {path}");
            }
        }

        string report = Path.Combine(probes, "generators.check.json");
        using JsonDocument document2 = JsonDocument.Parse(await File.ReadAllBytesAsync(report, ct));
        JsonElement probesReport = document2.RootElement;
        await Assert.That(probesReport.GetArrayLength()).IsGreaterThanOrEqualTo(3).Because("generator plus two parsers");
        var reported = new List<string>();
        foreach (JsonElement probe in probesReport.EnumerateArray())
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
                await Assert.That(inputs).Contains(M365TargetEvidence.GoalFile).Because(name);
                await Assert.That(inputs).Contains(M365TargetEvidence.EvidenceFile).Because(name);
            }
            else
            {
                await Assert.That(imports.Any(path => path.StartsWith("ghc-proxy/src/", StringComparison.Ordinal))).IsTrue()
                    .Because(name);
            }
        }

        await Assert.That(reported).Contains("generate-m365-oracle.ts");
        await Assert.That(reported).Contains("parse-count-thresholds.ts");
        await Assert.That(reported).Contains("parse-mutation-plan.ts");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SmokeChecks(CancellationToken ct)
    {
        using JsonDocument expected = JsonDocument.Parse(
            await File.ReadAllBytesAsync(M365TargetEvidence.EvidencePath("smoke-expected.json"), ct));
        string[] nonWindows = [.. expected.RootElement.GetProperty("nonWindows").EnumerateArray().Select(static item => item.GetString()!)];
        string[] windows = [.. expected.RootElement.GetProperty("windows").EnumerateArray().Select(static item => item.GetString()!)];
        string[] skippedOnWindows = [.. expected.RootElement.GetProperty("skippedOnWindows").EnumerateArray().Select(static item => item.GetString()!)];
        await Assert.That(nonWindows.Length).IsEqualTo(2);
        await Assert.That(windows.Length).IsEqualTo(1);
        await Assert.That(skippedOnWindows).Contains(nonWindows[1]);
        await Assert.That(windows).Contains(nonWindows[0]);

        string smoke = Environment.GetEnvironmentVariable("GHCP_SMOKE_RESULTS")
            ?? Path.Combine(M365TargetEvidence.Root(), "artifacts", "smoke.json");
        if (!File.Exists(smoke))
        {
            return;
        }

        using JsonDocument smokeDocument = JsonDocument.Parse(await File.ReadAllBytesAsync(smoke, ct));
        string rid = smokeDocument.RootElement.GetProperty("rid").GetString()!;
        JsonElement checks = smokeDocument.RootElement.GetProperty("checks");
        Dictionary<string, string> statuses = checks.EnumerateArray()
            .ToDictionary(
                check => check.GetProperty("name").GetString()!,
                check => check.GetProperty("status").GetString()!,
                StringComparer.Ordinal);
        if (rid.StartsWith("win-", StringComparison.Ordinal))
        {
            foreach (string name in windows)
            {
                await Assert.That(statuses.GetValueOrDefault(name)).IsEqualTo("pass").Because($"{rid} {name}");
            }

            foreach (string name in skippedOnWindows)
            {
                await Assert.That(statuses.ContainsKey(name)).IsFalse().Because($"{rid} omits {name}");
            }
        }
        else
        {
            foreach (string name in nonWindows)
            {
                await Assert.That(statuses.GetValueOrDefault(name)).IsEqualTo("pass").Because($"{rid} {name}");
            }
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
