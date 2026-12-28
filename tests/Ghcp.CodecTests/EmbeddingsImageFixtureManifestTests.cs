using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class EmbeddingsImageFixtureManifestTests
{
    [Test]
    public async Task FixtureManifestsCoverEveryCaseAndOracleProvenance(CancellationToken ct)
    {
        string root = EmbeddingsImageEvidence.Root();
        foreach (string fixtureRoot in EmbeddingsImageEvidence.FixtureRoots)
        {
            ct.ThrowIfCancellationRequested();
            string absoluteRoot = Path.Combine(root, fixtureRoot);
            string manifestPath = Path.Combine(absoluteRoot, "manifest.json");
            await Assert.That(File.Exists(manifestPath)).IsTrue().Because(manifestPath);
            using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(manifestPath, ct));
            JsonElement entry = manifest.RootElement;
            await Assert.That(entry.GetProperty("ghcProxyCommit").GetString())
                .IsEqualTo(EmbeddingsImageEvidence.PinnedCommit).Because(fixtureRoot);
            await Assert.That(entry.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(fixtureRoot);

            string[] generators = entry.GetProperty("generators").EnumerateArray()
                .Select(static item => item.GetString()!).ToArray();
            await Assert.That(generators.Length).IsGreaterThan(0).Because(fixtureRoot);
            foreach (string generator in generators)
            {
                await Assert.That(generator.StartsWith("bun docs/evidence/0014a-embeddings-images/probes/generate-", StringComparison.Ordinal))
                    .IsTrue().Because(generator);
                string script = generator["bun ".Length..];
                await Assert.That(File.Exists(Path.Combine(root, script))).IsTrue().Because(script);
            }

            JsonElement inputs = entry.GetProperty("inputs");
            await Assert.That(inputs.GetArrayLength()).IsGreaterThan(0).Because(fixtureRoot);
            foreach (JsonElement input in inputs.EnumerateArray())
            {
                string path = input.GetProperty("path").GetString()!;
                string sha = input.GetProperty("sha256").GetString()!;
                string absolute = Path.Combine(root, path);
                await Assert.That(File.Exists(absolute)).IsTrue().Because(path);
                await Assert.That(EmbeddingsImageEvidence.Sha256(absolute)).IsEqualTo(sha).Because(path);
            }

            var claimed = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (JsonElement file in entry.GetProperty("files").EnumerateArray())
            {
                string path = file.GetProperty("path").GetString()!;
                string sha = file.GetProperty("sha256").GetString()!;
                await Assert.That(path.StartsWith(fixtureRoot + "/", StringComparison.Ordinal)).IsTrue().Because(path);
                await Assert.That(claimed.TryAdd(path, sha)).IsTrue().Because(path);
                string absolute = Path.Combine(root, path);
                await Assert.That(File.Exists(absolute)).IsTrue().Because(path);
                await Assert.That(EmbeddingsImageEvidence.Sha256(absolute)).IsEqualTo(sha).Because(path);
            }

            string[] files = Directory.EnumerateFiles(absoluteRoot, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
                .Where(path => !path.EndsWith("/manifest.json", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .ToArray();
            await Assert.That(files.Length).IsGreaterThan(0).Because(fixtureRoot);
            foreach (string file in files)
            {
                await Assert.That(claimed.ContainsKey(file)).IsTrue().Because($"{fixtureRoot}: {file}");
            }

            await Assert.That(claimed.Count).IsEqualTo(files.Length).Because(fixtureRoot);
        }

        string probes = Path.Combine(root, EmbeddingsImageEvidence.Probes);
        string[] manifests = Directory.EnumerateFiles(probes, "*.manifest.json").Order(StringComparer.Ordinal).ToArray();
        await Assert.That(manifests.Length).IsGreaterThanOrEqualTo(6).Because("three generators, two parsers and check-generators");
        foreach (string manifest in manifests)
        {
            ct.ThrowIfCancellationRequested();
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(manifest, ct));
            JsonElement entry = document.RootElement;
            string command = entry.GetProperty("command").GetString()!;
            await Assert.That(command.StartsWith("bun docs/evidence/0014a-embeddings-images/probes/", StringComparison.Ordinal))
                .IsTrue().Because(manifest);
            string script = command["bun ".Length..];
            await Assert.That(File.Exists(Path.Combine(root, script))).IsTrue().Because(script);
            await Assert.That(entry.GetProperty("ghcProxyCommit").GetString())
                .IsEqualTo(EmbeddingsImageEvidence.PinnedCommit).Because(manifest);
            await Assert.That(entry.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(manifest);
            string[] inputNames = entry.GetProperty("inputs").EnumerateArray()
                .Select(static item => item.GetString()!).ToArray();
            await Assert.That(inputNames).Contains(EmbeddingsImageEvidence.GoalFile).Because(manifest);
            await Assert.That(inputNames).Contains(EmbeddingsImageEvidence.EvidenceFile).Because(manifest);
            foreach (JsonElement file in entry.GetProperty("files").EnumerateArray())
            {
                string path = file.GetProperty("path").GetString()!;
                string sha = file.GetProperty("sha256").GetString()!;
                await Assert.That(EmbeddingsImageEvidence.Sha256(Path.Combine(root, path))).IsEqualTo(sha)
                    .Because($"{manifest} {path}");
            }
        }

        string probesDir = Path.Combine(probes);
        foreach (string generator in new[]
                 {
                     "generate-embeddings-oracle", "generate-images-oracle", "generate-stream-oracle",
                     "parse-count-thresholds", "parse-mutation-plan",
                 })
        {
            string probeManifest = Path.Combine(probesDir, generator + ".manifest.json");
            await Assert.That(File.Exists(probeManifest)).IsTrue().Because(generator);
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(probeManifest, ct));
            await Assert.That(document.RootElement.GetProperty("command").GetString())
                .Contains(generator + ".ts", StringComparison.Ordinal).Because(generator);
        }
    }
}
