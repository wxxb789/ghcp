using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ResponsesEmulatorProvenanceTests
{
    private static readonly string[] ExpectedSmoke =
    [
        "emulator-create-continuation-local-resources",
        "emulator-stream-and-bridge-cells",
        "emulator-default-off-passthrough",
    ];

    private static async Task<JsonDocument> ReadJsonAsync(string relative, CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(ResponsesEmulatorEvidence.FilePath(relative), ct));

    private static IEnumerable<string> FixtureFiles()
    {
        foreach (string root in new[] { ResponsesEmulatorEvidence.CodecFixtures, ResponsesEmulatorEvidence.HostFixtures })
        {
            string absolute = ResponsesEmulatorEvidence.FilePath(root);
            foreach (string path in Directory.EnumerateFiles(absolute, "*", SearchOption.AllDirectories)
                         .Order(StringComparer.Ordinal))
            {
                yield return Path.GetRelativePath(ResponsesEmulatorEvidence.RepositoryRoot(), path).Replace('\\', '/');
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task FixtureManifestClaimsEveryFile(CancellationToken ct)
    {
        using JsonDocument manifest = await ReadJsonAsync(
            ResponsesEmulatorEvidence.ProbesRoot + "/fixtures.manifest.json",
            ct);
        JsonElement root = manifest.RootElement;
        string oracleSource = root.GetProperty("oracleSource").GetString()!;
        await Assert.That(oracleSource.Contains(ResponsesEmulatorEvidence.PinnedCommit, StringComparison.Ordinal)).IsTrue();

        var claims = root.GetProperty("files").EnumerateArray()
            .Select(static entry => (
                Path: entry.GetProperty("path").GetString()!,
                Sha: entry.GetProperty("sha256").GetString()!))
            .ToList();
        await Assert.That(claims.Count).IsGreaterThan(0);
        var counted = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((string relative, string sha) in claims)
        {
            ct.ThrowIfCancellationRequested();
            counted[relative] = counted.TryGetValue(relative, out int count) ? count + 1 : 1;
            await Assert.That(ResponsesEmulatorEvidence.Sha256(ResponsesEmulatorEvidence.FilePath(relative)))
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
    public async Task ProbeManifestClaimsInputsOutputs(CancellationToken ct)
    {
        string probesRoot = ResponsesEmulatorEvidence.FilePath(ResponsesEmulatorEvidence.ProbesRoot);
        string[] manifests = Directory.EnumerateFiles(probesRoot, "*.manifest.json")
            .Where(static path => !string.Equals(Path.GetFileName(path), "fixtures.manifest.json", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();
        await Assert.That(manifests.Length).IsGreaterThanOrEqualTo(5);
        foreach (string manifestPath in manifests)
        {
            ct.ThrowIfCancellationRequested();
            using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(manifestPath, ct));
            JsonElement root = manifest.RootElement;
            string name = Path.GetFileName(manifestPath);
            await Assert.That(root.GetProperty("ghcProxyCommit").GetString())
                .IsEqualTo(ResponsesEmulatorEvidence.PinnedCommit)
                .Because(name);
            await Assert.That(root.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(name);
            string[] inputs = [.. root.GetProperty("inputs").EnumerateArray().Select(static item => item.GetString()!)];
            await Assert.That(inputs).Contains(ResponsesEmulatorEvidence.GoalFile).Because(name);
            await Assert.That(inputs).Contains(ResponsesEmulatorEvidence.EvidenceFile).Because(name);
            JsonElement files = root.GetProperty("files");
            await Assert.That(files.GetArrayLength()).IsGreaterThan(0).Because(name);
            foreach (JsonElement file in files.EnumerateArray())
            {
                string relative = file.GetProperty("path").GetString()!;
                await Assert.That(ResponsesEmulatorEvidence.Sha256(ResponsesEmulatorEvidence.FilePath(relative)))
                    .IsEqualTo(file.GetProperty("sha256").GetString()!)
                    .Because($"{name}: {relative}");
            }
        }

        using JsonDocument check = await ReadJsonAsync(
            ResponsesEmulatorEvidence.ProbesRoot + "/generators.check.json",
            ct);
        var reported = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonElement entry in check.RootElement.EnumerateArray())
        {
            string file = entry.GetProperty("file").GetString()!;
            reported[file] = entry;
            string path = ResponsesEmulatorEvidence.ProbesRoot + "/" + file;
            string sha = entry.GetProperty("sha256").GetString()!;
            await Assert.That(ResponsesEmulatorEvidence.Sha256Lf(ResponsesEmulatorEvidence.FilePath(path)))
                .IsEqualTo(sha)
                .Because(file);
            string kind = entry.GetProperty("kind").GetString()!;
            string[] imports = [.. entry.GetProperty("imports").EnumerateArray().Select(static item => item.GetString()!)];
            await Assert.That(imports.Length).IsGreaterThan(0).Because(file);
            if (kind == "markdown")
            {
                await Assert.That(imports).Contains("mdast-util-from-markdown").Because(file);
                await Assert.That(imports).Contains("mdast-util-gfm").Because(file);
                string[] inputs = [.. entry.GetProperty("inputs").EnumerateArray().Select(static item => item.GetString()!)];
                await Assert.That(inputs).Contains(ResponsesEmulatorEvidence.GoalFile).Because(file);
                await Assert.That(inputs).Contains(ResponsesEmulatorEvidence.EvidenceFile).Because(file);
            }
            else
            {
                await Assert.That(imports.Any(static import =>
                    import.StartsWith("ghc-proxy/src/", StringComparison.Ordinal))).IsTrue().Because(file);
            }
        }

        foreach (string required in new[]
                 {
                     "generate-emulator-oracles.ts",
                     "parse-emulator-tables.ts",
                     "parse-mutation-plan.ts",
                 })
        {
            await Assert.That(reported.ContainsKey(required)).IsTrue().Because(required);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OracleAndThresholdShaClaims(CancellationToken ct)
    {
        using JsonDocument parserManifest = await ReadJsonAsync(
            ResponsesEmulatorEvidence.ProbesRoot + "/parse-emulator-tables.manifest.json",
            ct);
        var parserClaims = parserManifest.RootElement.GetProperty("files").EnumerateArray()
            .ToDictionary(
                static entry => entry.GetProperty("path").GetString()!,
                static entry => entry.GetProperty("sha256").GetString()!,
                StringComparer.Ordinal);
        foreach (string required in new[]
                 {
                     ResponsesEmulatorEvidence.ProbesRoot + "/matrix-rows.oracle.json",
                     ResponsesEmulatorEvidence.ProbesRoot + "/count-thresholds.oracle.json",
                     ResponsesEmulatorEvidence.EvidenceRoot + "/count-thresholds.json",
                 })
        {
            await Assert.That(parserClaims.TryGetValue(required, out string? sha)).IsTrue().Because(required);
            await Assert.That(ResponsesEmulatorEvidence.Sha256(ResponsesEmulatorEvidence.FilePath(required)))
                .IsEqualTo(sha)
                .Because(required);
        }

        using JsonDocument generatorManifest = await ReadJsonAsync(
            ResponsesEmulatorEvidence.ProbesRoot + "/generate-emulator-oracles.manifest.json",
            ct);
        var generatorClaims = generatorManifest.RootElement.GetProperty("files").EnumerateArray()
            .ToDictionary(
                static entry => entry.GetProperty("path").GetString()!,
                static entry => entry.GetProperty("sha256").GetString()!,
                StringComparer.Ordinal);
        foreach (string name in new[] { "prepare", "decorate", "resource", "input-tokens" })
        {
            string relative = ResponsesEmulatorEvidence.CodecFixtures + "/" + name + ".oracle.json";
            await Assert.That(generatorClaims.TryGetValue(relative, out string? sha)).IsTrue().Because(relative);
            await Assert.That(ResponsesEmulatorEvidence.Sha256(ResponsesEmulatorEvidence.FilePath(relative)))
                .IsEqualTo(sha)
                .Because(relative);
        }

        using JsonDocument thresholds = await ReadJsonAsync(
            ResponsesEmulatorEvidence.EvidenceRoot + "/count-thresholds.json",
            ct);
        using JsonDocument thresholdsOracle = await ReadJsonAsync(
            ResponsesEmulatorEvidence.ProbesRoot + "/count-thresholds.oracle.json",
            ct);
        await Assert.That(ResponsesEmulatorFixture.Canonical(JsonNode.Parse(thresholds.RootElement.GetRawText())))
            .IsEqualTo(ResponsesEmulatorFixture.Canonical(JsonNode.Parse(thresholdsOracle.RootElement.GetRawText())));

        using JsonDocument smoke = await ReadJsonAsync(
            ResponsesEmulatorEvidence.EvidenceRoot + "/smoke-expected.json",
            ct);
        string[] smokeNames = [.. smoke.RootElement.EnumerateArray().Select(static item => item.GetString()!).Order(StringComparer.Ordinal)];
        string[] expectedSmoke = [.. ExpectedSmoke.Order(StringComparer.Ordinal)];
        await Assert.That(smokeNames.SequenceEqual(expectedSmoke)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
