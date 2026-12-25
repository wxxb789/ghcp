using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// Committed-file provenance for 0009: every fixture and probe output is claimed by exactly one probe
/// manifest entry with a matching sha256, and every manifest names the pinned reference clean.
/// </summary>
public sealed class MessagesToResponsesProvenanceTests
{
    private static List<(string Manifest, string Path, string Sha)> Claims()
    {
        var claims = new List<(string, string, string)>();
        foreach (string manifest in MessagesToResponsesEvidence.Manifests())
        {
            using JsonDocument document = MessagesToResponsesEvidence.ReadManifest(manifest);
            string name = Path.GetFileName(manifest);
            foreach (JsonElement file in document.RootElement.GetProperty("files").EnumerateArray())
            {
                claims.Add((
                    name,
                    file.GetProperty("path").GetString()!,
                    file.GetProperty("sha256").GetString()!));
            }
        }

        return claims;
    }

    [Test, Timeout(10_000)]
    public async Task EveryClaimedFileMatchesItsSha256(CancellationToken ct)
    {
        List<(string Manifest, string Path, string Sha)> claims = Claims();
        await Assert.That(claims.Count).IsGreaterThan(0);
        foreach ((string manifest, string path, string sha) in claims)
        {
            string full = MessagesToResponsesEvidence.Path(path);
            await Assert.That(File.Exists(full)).IsTrue().Because($"{manifest}: {path}");
            await Assert.That(MessagesToResponsesEvidence.Sha256(full)).IsEqualTo(sha).Because($"{manifest}: {path}");
        }
    }

    [Test, Timeout(10_000)]
    public async Task EveryFixtureIsClaimedExactlyOnce(CancellationToken ct)
    {
        List<(string Manifest, string Path, string Sha)> claims = Claims();
        var counted = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((string _, string path, string _) in claims)
        {
            counted[path] = counted.TryGetValue(path, out int count) ? count + 1 : 1;
        }

        string fixtureRoot = MessagesToResponsesEvidence.Path("tests/Ghcp.CodecTests/Fixtures/MessagesToResponses");
        int fixtures = 0;
        foreach (string path in Directory.EnumerateFiles(fixtureRoot, "*.json", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(MessagesToResponsesEvidence.RepositoryRoot(), path)
                .Replace('\\', '/');
            fixtures++;
            await Assert.That(counted.TryGetValue(relative, out int owners) ? owners : 0)
                .IsEqualTo(1)
                .Because(relative);
        }

        // 47 request rows (in/oracle/meta plus out.responses, .error or .effects) plus the
        // 19 response rows, 25 stream rows and the parsed matrix oracle.
        await Assert.That(fixtures).IsEqualTo(294);
    }

    [Test, Timeout(10_000)]
    public async Task EveryManifestNamesThePinnedReferenceClean(CancellationToken ct)
    {
        var manifests = MessagesToResponsesEvidence.Manifests().ToList();
        await Assert.That(manifests.Count).IsGreaterThanOrEqualTo(2);
        foreach (string manifest in manifests)
        {
            using JsonDocument document = MessagesToResponsesEvidence.ReadManifest(manifest);
            string name = Path.GetFileName(manifest);
            await Assert.That(document.RootElement.GetProperty("ghcProxyCommit").GetString())
                .IsEqualTo(MessagesToResponsesEvidence.PinnedCommit)
                .Because(name);
            await Assert.That(document.RootElement.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(name);
        }

        using JsonDocument parser = MessagesToResponsesEvidence.ReadManifest(
            MessagesToResponsesEvidence.Path("docs/evidence/0009-messages-responses-translation/probes/parse-mapping-tables.manifest.json"));
        JsonElement claimed = parser.RootElement.GetProperty("files").EnumerateArray()
            .First(file => file.GetProperty("path").GetString()!.EndsWith("matrix-rows.oracle.json", StringComparison.Ordinal));
        await Assert.That(MessagesToResponsesEvidence.Sha256(
                MessagesToResponsesEvidence.Path(claimed.GetProperty("path").GetString()!)))
            .IsEqualTo(claimed.GetProperty("sha256").GetString());
    }
}
