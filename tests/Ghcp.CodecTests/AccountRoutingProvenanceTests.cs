using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The routing fixture tree is claimed once, probe manifests name their goal/evidence inputs and pinned
/// reference, the generator closure reaches the pinned ghc-proxy sources with mdast parsers declared, and
/// finally the two 0013a smoke checks passed in a published smoke artifact when one is present.
/// </summary>
public sealed class AccountRoutingProvenanceTests
{
    private static readonly string[] SmokeChecks =
    [
        "Goal 0013a hostname routing and 421",
        "Goal 0013a routing rejects process-wide credential overrides",
    ];

    [Test, Timeout(10_000)]
    public async Task FixturesAndProbesArePinnedAndSmokePasses(CancellationToken ct)
    {
        string root = AccountRoutingEvidence.Root();
        string fixtures = Path.Combine(root, AccountRoutingEvidence.Fixtures);
        Dictionary<string, List<string>> claims = AccountRoutingEvidence.Claims(fixtures);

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
            .IsEqualTo(AccountRoutingEvidence.PinnedCommit);
        await Assert.That(fixtureManifest.RootElement.GetProperty("ghcProxyClean").GetBoolean()).IsTrue();

        string probes = Path.Combine(root, AccountRoutingEvidence.Probes);
        string[] manifests = [.. Directory.EnumerateFiles(probes, "*.manifest.json").OrderBy(static path => path, StringComparer.Ordinal)];
        await Assert.That(manifests.Length).IsGreaterThanOrEqualTo(4).Because("generator, both parsers and check-generators");
        foreach (string manifest in manifests)
        {
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(manifest, ct));
            JsonElement entry = document.RootElement;
            string[] inputs = [.. entry.GetProperty("inputs").EnumerateArray().Select(static item => item.GetString()!)];
            await Assert.That(inputs).Contains(AccountRoutingEvidence.GoalFile).Because(manifest);
            await Assert.That(inputs).Contains(AccountRoutingEvidence.EvidenceFile).Because(manifest);
            await Assert.That(entry.GetProperty("ghcProxyCommit").GetString())
                .IsEqualTo(AccountRoutingEvidence.PinnedCommit).Because(manifest);
            await Assert.That(entry.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(manifest);
            JsonElement files = entry.GetProperty("files");
            await Assert.That(files.GetArrayLength()).IsGreaterThan(0).Because(manifest);
            foreach (JsonElement file in files.EnumerateArray())
            {
                string path = file.GetProperty("path").GetString()!;
                string sha256 = file.GetProperty("sha256").GetString()!;
                string absolute = Path.Combine(root, path);
                await Assert.That(File.Exists(absolute)).IsTrue().Because($"{manifest} claims {path}");
                await Assert.That(AccountRoutingEvidence.Sha256(absolute)).IsEqualTo(sha256).Because($"{manifest} {path}");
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
                await Assert.That(inputs).Contains(AccountRoutingEvidence.GoalFile).Because(name);
                await Assert.That(inputs).Contains(AccountRoutingEvidence.EvidenceFile).Because(name);
            }
            else
            {
                await Assert.That(imports.Any(path => path.StartsWith("ghc-proxy/src/", StringComparison.Ordinal))).IsTrue()
                    .Because(name);
            }
        }

        await Assert.That(reported).Contains("generate-account-routing-oracle.ts");
        await Assert.That(reported).Contains("parse-count-thresholds.ts");
        await Assert.That(reported).Contains("parse-mutation-plan.ts");

        string smoke = Environment.GetEnvironmentVariable("GHCP_SMOKE_RESULTS")
            ?? Path.Combine(root, "artifacts", "smoke.json");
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

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
