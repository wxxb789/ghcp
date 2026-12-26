using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// Committed-file provenance for 0010a: every fixture and probe output is claimed by exactly one
/// probe manifest entry with a matching sha256, and every manifest names the pinned reference clean.
/// </summary>
public sealed class ResponsesChatBridgeProvenanceTests
{
    private const string EvidenceRoot = "docs/evidence/0010a-responses-chat-bridge";
    private const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";

    private static string RepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "Ghcp.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        return directory ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static string PathOf(string relative) => Path.Combine(RepositoryRoot(), relative);

    private static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static IEnumerable<string> Manifests() =>
        Directory.EnumerateFiles(PathOf(EvidenceRoot + "/probes"), "*.manifest.json").Order(StringComparer.Ordinal);

    private static List<(string Manifest, string Path, string Sha)> Claims()
    {
        var claims = new List<(string, string, string)>();
        foreach (string manifest in Manifests())
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifest));
            string name = Path.GetFileName(manifest);
            foreach (JsonElement file in document.RootElement.GetProperty("files").EnumerateArray())
            {
                claims.Add((name, file.GetProperty("path").GetString()!, file.GetProperty("sha256").GetString()!));
            }
        }

        return claims;
    }

    [Test, Timeout(10_000)]
    public async Task EveryClaimedFileMatchesItsSha256(CancellationToken ct)
    {
        List<(string Manifest, string Path, string Sha)> claims = Claims();
        await Assert.That(claims.Count).IsGreaterThan(0);
        foreach ((string manifest, string relative, string sha) in claims)
        {
            ct.ThrowIfCancellationRequested();
            string full = PathOf(relative);
            await Assert.That(File.Exists(full)).IsTrue().Because($"{manifest}: {relative}");
            await Assert.That(Sha256(full)).IsEqualTo(sha).Because($"{manifest}: {relative}");
        }
    }

    [Test, Timeout(10_000)]
    public async Task EveryFixtureFileIsClaimedExactlyOnce(CancellationToken ct)
    {
        var counted = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((string _, string relative, string _) in Claims())
        {
            counted[relative] = counted.TryGetValue(relative, out int count) ? count + 1 : 1;
        }

        int fixtures = 0;
        foreach (string root in new[]
                 {
                     "tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge",
                     "tests/Ghcp.HostTests/Fixtures/ResponsesChatBridge",
                 })
        {
            foreach (string path in Directory.EnumerateFiles(PathOf(root), "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(RepositoryRoot(), path).Replace('\\', '/');
                fixtures++;
                await Assert.That(counted.TryGetValue(relative, out int owners) ? owners : 0)
                    .IsEqualTo(1)
                    .Because(relative);
            }
        }

        await Assert.That(fixtures).IsGreaterThan(700);
    }

    [Test, Timeout(10_000)]
    public async Task ProbeManifestsNameThePinnedReferenceAndClaimParsedOracles(CancellationToken ct)
    {
        var manifests = Manifests().ToList();
        await Assert.That(manifests.Count).IsGreaterThanOrEqualTo(3);
        foreach (string manifest in manifests)
        {
            ct.ThrowIfCancellationRequested();
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifest));
            string name = Path.GetFileName(manifest);
            await Assert.That(document.RootElement.GetProperty("ghcProxyCommit").GetString())
                .IsEqualTo(PinnedCommit).Because(name);
            await Assert.That(document.RootElement.GetProperty("ghcProxyClean").GetBoolean())
                .IsTrue().Because(name);
            if (document.RootElement.TryGetProperty("inputs", out JsonElement inputs))
            {
                foreach (JsonElement entry in inputs.EnumerateArray())
                {
                    string relative = entry.GetProperty("path").GetString()!;
                    await Assert.That(Sha256(PathOf(relative)))
                        .IsEqualTo(entry.GetProperty("sha256").GetString()!).Because($"{name}: {relative}");
                }
            }
        }

        string parserManifest = Manifests().Single(static path =>
            Path.GetFileName(path) == "parse-bridge-tables.manifest.json");
        using JsonDocument parser = JsonDocument.Parse(File.ReadAllBytes(parserManifest));
        var claimed = parser.RootElement.GetProperty("files").EnumerateArray()
            .ToDictionary(
                static entry => entry.GetProperty("path").GetString()!,
                static entry => entry.GetProperty("sha256").GetString()!,
                StringComparer.Ordinal);
        foreach (string required in new[]
                 {
                     "tests/Ghcp.CodecTests/Fixtures/ResponsesChatBridge/matrix-rows.oracle.json",
                     EvidenceRoot + "/probes/matrix-rows.oracle.json",
                     EvidenceRoot + "/probes/count-thresholds.oracle.json",
                     EvidenceRoot + "/count-thresholds.json",
                 })
        {
            await Assert.That(claimed.TryGetValue(required, out string? sha)).IsTrue().Because(required);
            await Assert.That(Sha256(PathOf(required))).IsEqualTo(sha).Because(required);
        }
    }
}
