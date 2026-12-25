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
            // `parse-mutation-plan.ts` records `inputs`/`outputs` (the 0007c layout); the oracle
            // generators record `files`. Both claim committed paths by sha256.
            JsonElement claimsElement = document.RootElement.TryGetProperty("files", out JsonElement files)
                ? files
                : document.RootElement.GetProperty("outputs");
            foreach (JsonElement file in claimsElement.EnumerateArray())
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

        // A manifest's inputs (the goal and evidence narrative for `parse-mutation-plan.ts`) are pinned
        // too, so a later edit to either file without re-running the probe fails here.
        int inputManifests = 0;
        foreach (string manifest in MessagesToResponsesEvidence.Manifests())
        {
            using JsonDocument document = MessagesToResponsesEvidence.ReadManifest(manifest);
            if (!document.RootElement.TryGetProperty("inputs", out JsonElement inputs))
            {
                continue;
            }

            inputManifests++;
            string name = Path.GetFileName(manifest);
            string declared = string.Join(
                ",",
                inputs.EnumerateArray()
                    .Select(entry => entry.GetProperty("path").GetString()!)
                    .Order(StringComparer.Ordinal));
            await Assert.That(declared).IsEqualTo(
                "docs/evidence/0009-messages-responses-translation.md,goals/0009-messages-responses-translation.md")
                .Because(name);
            foreach (JsonElement entry in inputs.EnumerateArray())
            {
                string path = entry.GetProperty("path").GetString()!;
                string full = MessagesToResponsesEvidence.Path(path);
                await Assert.That(File.Exists(full)).IsTrue().Because($"{name}: {path}");
                await Assert.That(MessagesToResponsesEvidence.Sha256(full))
                    .IsEqualTo(entry.GetProperty("sha256").GetString()!)
                    .Because($"{name}: {path}");
            }
        }

        await Assert.That(inputManifests).IsGreaterThan(0);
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

        // 50 request rows (in/oracle/meta plus out.responses, .error or .effects) plus the
        // 21 response rows, 33 stream rows and the parsed matrix oracle.
        await Assert.That(fixtures).IsEqualTo(322);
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
            string? commit = document.RootElement.TryGetProperty("ghcProxyCommit", out JsonElement full)
                ? full.GetString()
                : document.RootElement.TryGetProperty("pinnedCommit", out JsonElement pinned) ? pinned.GetString() : null;
            await Assert.That(commit is not null
                    && MessagesToResponsesEvidence.PinnedCommit.StartsWith(commit, StringComparison.Ordinal))
                .IsTrue()
                .Because(name);
            if (document.RootElement.TryGetProperty("ghcProxyClean", out JsonElement clean))
            {
                await Assert.That(clean.GetBoolean()).IsTrue().Because(name);
            }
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
