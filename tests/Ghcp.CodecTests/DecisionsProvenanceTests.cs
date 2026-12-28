using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DecisionsProvenanceTests
{
    [Test]
    public async Task FixturesAndProbesArePinnedAndSmokePasses(CancellationToken ct)
    {
        string root = DecisionsEvidence.Root();
        foreach (string fixtureRoot in DecisionsEvidence.FixtureRoots)
        {
            string absoluteRoot = Path.Combine(root, fixtureRoot);
            Dictionary<string, List<string>> claims = DecisionsEvidence.Claims(absoluteRoot);
            string[] files = Directory.EnumerateFiles(absoluteRoot, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
                .Where(path => !path.EndsWith("/manifest.json", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .ToArray();
            string[] unclaimed = files.Where(path => !claims.ContainsKey(path)).ToArray();
            await Assert.That(unclaimed).IsEmpty().Because(fixtureRoot + ": " + string.Join(Environment.NewLine, unclaimed));
            string[] duplicated = claims.Where(static claim => claim.Value.Count != 1)
                .Select(static claim => claim.Key)
                .Order(StringComparer.Ordinal)
                .ToArray();
            await Assert.That(duplicated).IsEmpty().Because(fixtureRoot);
        }

        string probes = Path.Combine(root, DecisionsEvidence.Probes);
        string[] manifests = Directory.EnumerateFiles(probes, "*.manifest.json").Order(StringComparer.Ordinal).ToArray();
        await Assert.That(manifests.Length).IsGreaterThanOrEqualTo(9)
            .Because("six generators, two parsers and check-generators");
        foreach (string manifest in manifests)
        {
            using JsonDocument document = Document(manifest);
            JsonElement entry = document.RootElement;
            string[] inputs = entry.GetProperty("inputs").EnumerateArray().Select(static item => item.GetString()!).ToArray();
            await Assert.That(inputs).Contains(DecisionsEvidence.GoalFile).Because(manifest);
            await Assert.That(inputs).Contains(DecisionsEvidence.EvidenceFile).Because(manifest);
            await Assert.That(entry.GetProperty("ghcProxyCommit").GetString())
                .IsEqualTo(DecisionsEvidence.PinnedCommit).Because(manifest);
            await Assert.That(entry.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(manifest);
            JsonElement files = entry.GetProperty("files");
            await Assert.That(files.GetArrayLength()).IsGreaterThan(0).Because(manifest);
            foreach (JsonElement file in files.EnumerateArray())
            {
                string path = file.GetProperty("path").GetString()!;
                string sha = file.GetProperty("sha256").GetString()!;
                string absolute = Path.Combine(root, path);
                await Assert.That(File.Exists(absolute)).IsTrue().Because($"{manifest} claims {path}");
                await Assert.That(DecisionsEvidence.Sha256(absolute)).IsEqualTo(sha).Because($"{manifest} {path}");
            }
        }

        string reportPath = Path.Combine(probes, "generators.check.json");
        using JsonDocument report = Document(reportPath);
        var reported = new List<string>();
        foreach (JsonElement probe in report.RootElement.EnumerateArray())
        {
            string name = probe.GetProperty("file").GetString()!;
            reported.Add(name);
            string kind = probe.GetProperty("kind").GetString()!;
            string[] imports = probe.GetProperty("imports").EnumerateArray().Select(static item => item.GetString()!).ToArray();
            await Assert.That(imports.Length).IsGreaterThan(0).Because(name);
            if (kind == "markdown")
            {
                await Assert.That(imports).Contains("mdast-util-from-markdown").Because(name);
                await Assert.That(imports).Contains("mdast-util-gfm").Because(name);
                string[] inputs = probe.GetProperty("inputs").EnumerateArray().Select(static item => item.GetString()!).ToArray();
                await Assert.That(inputs).Contains(DecisionsEvidence.GoalFile).Because(name);
                await Assert.That(inputs).Contains(DecisionsEvidence.EvidenceFile).Because(name);
            }
            else
            {
                await Assert.That(imports.Any(path => path.StartsWith("ghc-proxy/src/", StringComparison.Ordinal))).IsTrue()
                    .Because(name);
            }
        }

        foreach (string name in DecisionsEvidence.GeneratorScripts)
        {
            await Assert.That(reported).Contains(name);
        }

        using JsonDocument expected = await DecisionsEvidence.ReadJsonAsync(DecisionsEvidence.SmokeExpected, ct);
        string[] smokeNames = expected.RootElement.EnumerateArray().Select(static item => item.GetString()!).ToArray();
        await Assert.That(smokeNames.SequenceEqual(["smoke-decisions-native", "smoke-systemone"])).IsTrue()
            .Because(string.Join(", ", smokeNames));

        string smoke = Environment.GetEnvironmentVariable("GHCP_SMOKE_RESULTS")
            ?? Path.Combine(root, "artifacts", "smoke.json");
        if (!File.Exists(smoke))
        {
            return;
        }

        using JsonDocument smokeDocument = JsonDocument.Parse(await File.ReadAllBytesAsync(smoke, ct));
        JsonElement checks = smokeDocument.RootElement.GetProperty("checks");
        foreach (string name in smokeNames)
        {
            string? status = checks.EnumerateArray()
                .Where(check => string.Equals(check.GetProperty("name").GetString(), name, StringComparison.Ordinal))
                .Select(static check => check.GetProperty("status").GetString())
                .SingleOrDefault();
            await Assert.That(status).IsEqualTo("pass").Because(name);
        }
    }

    private static JsonDocument Document(string path) => JsonDocument.Parse(File.ReadAllBytes(path));
}
