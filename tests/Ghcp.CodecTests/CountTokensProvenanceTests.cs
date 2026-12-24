using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The fixture tree is claimed exactly once, the probe manifests name their inputs and outputs, and the
/// generator closure report reaches the pinned ghc-proxy checkout or `gpt-tokenizer`.
/// </summary>
public sealed class CountTokensProvenanceTests
{
    [Test, Timeout(10_000)]
    public async Task EveryFixtureIsClaimedOnceWithItsSha256(CancellationToken ct)
    {
        string root = CountTokensEvidence.Root();
        string fixtures = Path.Combine(root, CountTokensEvidence.Fixtures);
        Dictionary<string, List<string>> claims = CountTokensEvidence.Claims(fixtures);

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

        using JsonDocument oracleRoot = JsonDocument.Parse(
            await File.ReadAllBytesAsync(Path.Combine(fixtures, "manifest.json"), ct));
        await Assert.That(oracleRoot.RootElement.GetProperty("ghcProxyCommit").GetString())
            .IsEqualTo(CountTokensEvidence.PinnedCommit);
        await Assert.That(oracleRoot.RootElement.GetProperty("cases").GetInt32()).IsEqualTo(39);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ProbeManifestsListTheirInputsAndOutputs(CancellationToken ct)
    {
        string root = CountTokensEvidence.Root();
        string directory = Path.Combine(root, CountTokensEvidence.Probes);
        string[] manifests = [.. Directory.EnumerateFiles(directory, "*.manifest.json").OrderBy(static path => path, StringComparer.Ordinal)];
        await Assert.That(manifests.Length).IsGreaterThanOrEqualTo(4).Because("three oracle probes and the compiler check");

        foreach (string manifest in manifests)
        {
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(manifest, ct));
            JsonElement entry = document.RootElement;
            string[] inputs = [.. entry.GetProperty("inputs").EnumerateArray().Select(static item => item.GetString()!)];
            await Assert.That(inputs).Contains("goals/0007d-count-tokens-tokenizer.md").Because(manifest);
            await Assert.That(inputs).Contains("docs/evidence/0007d-count-tokens-tokenizer.md").Because(manifest);
            await Assert.That(entry.GetProperty("files").GetArrayLength()).IsGreaterThan(0).Because(manifest);
            if (entry.TryGetProperty("ghcProxyCommit", out JsonElement commit))
            {
                await Assert.That(commit.GetString()).IsEqualTo(CountTokensEvidence.PinnedCommit).Because(manifest);
                await Assert.That(entry.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(manifest);
            }
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GeneratorClosureReachesThePinnedReference(CancellationToken ct)
    {
        string root = CountTokensEvidence.Root();
        string report = Path.Combine(root, CountTokensEvidence.Probes, "generators.check.json");
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(report, ct));
        JsonElement probes = document.RootElement.GetProperty("probes");
        await Assert.That(probes.GetArrayLength()).IsGreaterThanOrEqualTo(5).Because("five oracle probes");
        foreach (JsonElement probe in probes.EnumerateArray())
        {
            string name = probe.GetProperty("file").GetString()!;
            bool reachesReference = probe.GetProperty("reachesReference").GetBoolean();
            bool nodeOnly = probe.GetProperty("nodeOnly").GetBoolean();
            await Assert.That(reachesReference || nodeOnly).IsTrue().Because(name);
            await Assert.That(probe.GetProperty("imports").GetArrayLength()).IsGreaterThan(0).Because(name);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
