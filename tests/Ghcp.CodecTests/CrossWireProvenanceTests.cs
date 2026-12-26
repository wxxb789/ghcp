using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CrossWireProvenanceTests
{
    private const string EvidenceRoot = "docs/evidence/0010b-cross-wire-cells";
    private const string ProbesRoot = EvidenceRoot + "/probes";

    private static IEnumerable<string> FixtureFiles()
    {
        foreach (string root in new[]
                 {
                     "tests/Ghcp.CodecTests/Fixtures/CrossWire",
                     "tests/Ghcp.HostTests/Fixtures/CrossWire",
                 })
        {
            string full = CrossWireEvidence.FilePath(root);
            if (!Directory.Exists(full))
            {
                continue;
            }

            foreach (string path in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
            {
                yield return Path.GetRelativePath(CrossWireEvidence.RepositoryRoot(), path).Replace('\\', '/');
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task FixtureManifestClaimsEveryFile(CancellationToken ct)
    {
        string manifestPath = CrossWireEvidence.FilePath(ProbesRoot + "/fixtures.manifest.json");
        using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(manifestPath, ct));
        JsonElement root = manifest.RootElement;
        await Assert.That(root.GetProperty("oracleSource").GetString()).IsEqualTo("hand-authored");
        var claims = root.GetProperty("files").EnumerateArray()
            .Select(static entry => (Path: entry.GetProperty("path").GetString()!, Sha: entry.GetProperty("sha256").GetString()!))
            .ToList();
        await Assert.That(claims.Count).IsGreaterThan(0);
        var counted = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((string relative, string sha) in claims)
        {
            ct.ThrowIfCancellationRequested();
            counted[relative] = counted.TryGetValue(relative, out int count) ? count + 1 : 1;
            await Assert.That(CrossWireEvidence.Sha256(CrossWireEvidence.FilePath(relative))).IsEqualTo(sha).Because(relative);
        }

        foreach (string relative in FixtureFiles())
        {
            ct.ThrowIfCancellationRequested();
            await Assert.That(counted.TryGetValue(relative, out int owners) ? owners : 0)
                .IsEqualTo(1)
                .Because(relative);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ProbeManifestClaimsInputsOutputs(CancellationToken ct)
    {
        string probes = CrossWireEvidence.FilePath(ProbesRoot);
        string[] manifests = Directory.EnumerateFiles(probes, "*.manifest.json").Order(StringComparer.Ordinal).ToArray();
        await Assert.That(manifests.Length).IsGreaterThanOrEqualTo(3);
        foreach (string manifestPath in manifests)
        {
            ct.ThrowIfCancellationRequested();
            using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(manifestPath, ct));
            JsonElement root = manifest.RootElement;
            string name = Path.GetFileName(manifestPath);
            if (root.TryGetProperty("files", out JsonElement files))
            {
                foreach (JsonElement entry in files.EnumerateArray())
                {
                    string relative = entry.GetProperty("path").GetString()!;
                    await Assert.That(CrossWireEvidence.Sha256(CrossWireEvidence.FilePath(relative)))
                        .IsEqualTo(entry.GetProperty("sha256").GetString()!).Because($"{name}: {relative}");
                }
            }

            if (root.TryGetProperty("inputs", out JsonElement inputs))
            {
                foreach (JsonElement entry in inputs.EnumerateArray())
                {
                    string relative = entry.GetProperty("path").GetString()!;
                    await Assert.That(CrossWireEvidence.Sha256(CrossWireEvidence.FilePath(relative)))
                        .IsEqualTo(entry.GetProperty("sha256").GetString()!).Because($"{name}: {relative}");
                }
            }
        }

        string checkPath = CrossWireEvidence.FilePath(ProbesRoot + "/generators.check.json");
        await Assert.That(File.Exists(checkPath)).IsTrue();
        using JsonDocument check = JsonDocument.Parse(await File.ReadAllBytesAsync(checkPath, ct));
        foreach (JsonElement entry in check.RootElement.GetProperty("generators").EnumerateArray())
        {
            string relative = entry.GetProperty("path").GetString()!;
            await Assert.That(CrossWireEvidence.Sha256(CrossWireEvidence.FilePath(relative)))
                .IsEqualTo(entry.GetProperty("sha256").GetString()!).Because(relative);
        }
    }

    [Test, Timeout(10_000)]
    public async Task OracleAndThresholdShaClaims(CancellationToken ct)
    {
        string parserManifestPath = CrossWireEvidence.FilePath(ProbesRoot + "/parse-cross-wire-tables.manifest.json");
        using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(parserManifestPath, ct));
        var claimed = manifest.RootElement.GetProperty("files").EnumerateArray()
            .ToDictionary(
                static entry => entry.GetProperty("path").GetString()!,
                static entry => entry.GetProperty("sha256").GetString()!,
                StringComparer.Ordinal);
        foreach (string required in new[]
                 {
                     EvidenceRoot + "/probes/matrix-rows.oracle.json",
                     EvidenceRoot + "/probes/count-thresholds.oracle.json",
                     EvidenceRoot + "/count-thresholds.json",
                 })
        {
            await Assert.That(claimed.TryGetValue(required, out string? sha)).IsTrue().Because(required);
            await Assert.That(CrossWireEvidence.Sha256(CrossWireEvidence.FilePath(required))).IsEqualTo(sha).Because(required);
        }

        string selectionPath = "tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge/selection.oracle.json";
        string selectionManifest = CrossWireEvidence.FilePath(
            "docs/evidence/0010a-responses-chat-bridge/probes/generate-responses-bridge.manifest.json");
        using JsonDocument selection = JsonDocument.Parse(await File.ReadAllBytesAsync(selectionManifest, ct));
        var selectionFiles = selection.RootElement.GetProperty("files").EnumerateArray()
            .ToDictionary(
                static entry => entry.GetProperty("path").GetString()!,
                static entry => entry.GetProperty("sha256").GetString()!,
                StringComparer.Ordinal);
        await Assert.That(selectionFiles.TryGetValue(selectionPath, out string? selectionSha)).IsTrue()
            .Because(selectionPath);
        await Assert.That(CrossWireEvidence.Sha256(CrossWireEvidence.FilePath(selectionPath))).IsEqualTo(selectionSha);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
