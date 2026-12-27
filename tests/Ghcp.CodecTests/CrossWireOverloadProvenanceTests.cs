using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CrossWireOverloadProvenanceTests
{
    private static readonly string[] ExpectedSmoke =
    [
        "cross-wire-overload-fallback",
        "cross-wire-overload-reach-off",
    ];

    private static IEnumerable<string> FixtureFiles()
    {
        string root = CrossWireFallbackEvidence.FilePath(
            "tests/Ghcp.CodecTests/Fixtures/GenerativePipeline/CrossWireFallback");
        foreach (string path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                     .Order(StringComparer.Ordinal))
        {
            yield return Path.GetRelativePath(CrossWireFallbackEvidence.RepositoryRoot(), path).Replace('\\', '/');
        }
    }

    private static async Task<JsonDocument> ReadJsonAsync(string relative, CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(CrossWireFallbackEvidence.FilePath(relative), ct));

    [Test, Timeout(10_000)]
    public async Task FixtureFilesClaimedExactlyOnceWithMatchingSha(CancellationToken ct)
    {
        using JsonDocument manifest = await ReadJsonAsync(
            CrossWireFallbackEvidence.ProbesRoot + "/fixtures.manifest.json",
            ct);
        JsonElement root = manifest.RootElement;
        await Assert.That(root.GetProperty("oracleSource").GetString()).IsEqualTo("hand-authored");
        var claims = root.GetProperty("files").EnumerateArray()
            .Select(static entry => (
                Path: entry.GetProperty("path").GetString()!,
                Sha: entry.GetProperty("sha256").GetString()!))
            .ToList();
        await Assert.That(claims.Count).IsEqualTo(2);

        var counted = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((string relative, string sha) in claims)
        {
            ct.ThrowIfCancellationRequested();
            counted[relative] = counted.TryGetValue(relative, out int count) ? count + 1 : 1;
            await Assert.That(CrossWireFallbackEvidence.Sha256(CrossWireFallbackEvidence.FilePath(relative)))
                .IsEqualTo(sha)
                .Because(relative);
        }

        foreach (string relative in FixtureFiles())
        {
            ct.ThrowIfCancellationRequested();
            await Assert.That(counted.TryGetValue(relative, out int owners) ? owners : 0)
                .IsEqualTo(1)
                .Because(relative);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ProbeManifestsAndGeneratorsMatch(CancellationToken ct)
    {
        string probesRoot = CrossWireFallbackEvidence.FilePath(CrossWireFallbackEvidence.ProbesRoot);
        string[] manifests = Directory.EnumerateFiles(probesRoot, "*.manifest.json")
            .Order(StringComparer.Ordinal)
            .ToArray();
        await Assert.That(manifests.Length).IsGreaterThanOrEqualTo(3);

        bool sawReference = false;
        foreach (string manifestPath in manifests)
        {
            ct.ThrowIfCancellationRequested();
            using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(manifestPath, ct));
            JsonElement root = manifest.RootElement;
            string name = Path.GetFileName(manifestPath);

            if (root.TryGetProperty("ghcProxyCommit", out JsonElement commit))
            {
                await Assert.That(commit.GetString()).IsEqualTo(CrossWireFallbackEvidence.PinnedCommit).Because(name);
                await Assert.That(root.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(name);
                sawReference = true;
            }

            if (root.TryGetProperty("pinned", out JsonElement pinned))
            {
                foreach (JsonElement entry in pinned.EnumerateArray())
                {
                    string path = entry.GetProperty("path").GetString()!;
                    string sha = entry.GetProperty("sha256").GetString()!;
                    await Assert.That(path.StartsWith("src/", StringComparison.Ordinal)).IsTrue().Because(path);
                    await Assert.That(sha.Length).IsEqualTo(64).Because(path);
                }
            }

            if (root.TryGetProperty("files", out JsonElement files))
            {
                await Assert.That(files.GetArrayLength()).IsGreaterThan(0).Because(name);
                foreach (JsonElement entry in files.EnumerateArray())
                {
                    string relative = entry.GetProperty("path").GetString()!;
                    await Assert.That(CrossWireFallbackEvidence.Sha256(CrossWireFallbackEvidence.FilePath(relative)))
                        .IsEqualTo(entry.GetProperty("sha256").GetString()!)
                        .Because($"{name}: {relative}");
                }
            }

            if (root.TryGetProperty("inputs", out JsonElement inputs))
            {
                foreach (JsonElement entry in inputs.EnumerateArray())
                {
                    string relative = entry.GetProperty("path").GetString()!;
                    await Assert.That(CrossWireFallbackEvidence.Sha256(CrossWireFallbackEvidence.FilePath(relative)))
                        .IsEqualTo(entry.GetProperty("sha256").GetString()!)
                        .Because($"{name}: {relative}");
                }
            }
        }

        await Assert.That(sawReference).IsTrue().Because("reference-fallback manifest must pin the ghc-proxy commit");

        string checkPath = Path.Combine(probesRoot, "generators.check.json");
        await Assert.That(File.Exists(checkPath)).IsTrue();
        using JsonDocument check = JsonDocument.Parse(await File.ReadAllBytesAsync(checkPath, ct));
        var generators = check.RootElement.GetProperty("generators").EnumerateArray().ToList();
        await Assert.That(generators.Count).IsEqualTo(4);
        foreach (JsonElement entry in generators)
        {
            string relative = entry.GetProperty("path").GetString()!;
            await Assert.That(CrossWireFallbackEvidence.Sha256(CrossWireFallbackEvidence.FilePath(relative)))
                .IsEqualTo(entry.GetProperty("sha256").GetString()!)
                .Because(relative);
            await Assert.That(entry.GetProperty("imports").GetArrayLength()).IsGreaterThan(0).Because(relative);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FrozenOracleThresholdClaimsAndSmokeMatch(CancellationToken ct)
    {
        string parserManifestPath = CrossWireFallbackEvidence.FilePath(
            CrossWireFallbackEvidence.ProbesRoot + "/parse-cross-wire-fallback-tables.manifest.json");
        using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(parserManifestPath, ct));
        var claimed = manifest.RootElement.GetProperty("files").EnumerateArray()
            .ToDictionary(
                static entry => entry.GetProperty("path").GetString()!,
                static entry => entry.GetProperty("sha256").GetString()!,
                StringComparer.Ordinal);
        foreach (string required in new[]
                 {
                     CrossWireFallbackEvidence.ProbesRoot + "/matrix-rows.oracle.json",
                     CrossWireFallbackEvidence.ProbesRoot + "/count-thresholds.oracle.json",
                     CrossWireFallbackEvidence.EvidenceRoot + "/count-thresholds.json",
                 })
        {
            await Assert.That(claimed.TryGetValue(required, out string? sha)).IsTrue().Because(required);
            await Assert.That(CrossWireFallbackEvidence.Sha256(CrossWireFallbackEvidence.FilePath(required)))
                .IsEqualTo(sha)
                .Because(required);
        }

        using JsonDocument fixtures = await ReadJsonAsync(
            CrossWireFallbackEvidence.ProbesRoot + "/fixtures.manifest.json",
            ct);
        JsonElement frozen = fixtures.RootElement.GetProperty("frozen").EnumerateArray()
            .Single(entry => entry.GetProperty("path").GetString() == CrossWireFallbackEvidence.FrozenOracleRelative);
        await Assert.That(frozen.GetProperty("sha256").GetString()).IsEqualTo(CrossWireFallbackEvidence.FrozenOracleSha);
        await Assert.That(CrossWireFallbackEvidence.Sha256(
                CrossWireFallbackEvidence.FilePath(CrossWireFallbackEvidence.FrozenOracleRelative)))
            .IsEqualTo(CrossWireFallbackEvidence.FrozenOracleSha);

        using JsonDocument frozenClaim = await ReadJsonAsync(
            "docs/evidence/0012-upstream-queue-recovery/probes/generate-overload-fallback.manifest.json",
            ct);
        JsonElement original = frozenClaim.RootElement.EnumerateArray()
            .Single(entry => entry.GetProperty("path").GetString() == CrossWireFallbackEvidence.FrozenOracleRelative);
        await Assert.That(original.GetProperty("sha256").GetString()).IsEqualTo(CrossWireFallbackEvidence.FrozenOracleSha);

        using JsonDocument expected = await ReadJsonAsync(
            CrossWireFallbackEvidence.EvidenceRoot + "/smoke-expected.json",
            ct);
        string[] expectedNames = expected.RootElement.EnumerateArray()
            .Select(static item => item.GetString()!)
            .ToArray();
        await Assert.That(expectedNames.SequenceEqual(ExpectedSmoke)).IsTrue()
            .Because(string.Join(", ", expectedNames));

        string smoke = Environment.GetEnvironmentVariable("GHCP_SMOKE_RESULTS")
            ?? Path.Combine(CrossWireFallbackEvidence.RepositoryRoot(), "artifacts", "smoke.json");
        if (!File.Exists(smoke))
        {
            return;
        }

        using JsonDocument smokeDocument = JsonDocument.Parse(await File.ReadAllBytesAsync(smoke, ct));
        JsonElement checks = smokeDocument.RootElement.GetProperty("checks");
        await Assert.That(smokeDocument.RootElement.GetProperty("ok").GetBoolean()).IsTrue();
        foreach (string name in ExpectedSmoke)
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
