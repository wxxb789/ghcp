using static Ghcp.CodecTests.TranslationOracleFiles;

namespace Ghcp.HostTests;

public sealed class TranslationOracleProvenanceHostTests
{
    [Test, Timeout(10_000)]
    public async Task HostOracleFixturesMatchManifests(CancellationToken ct)
    {
        string root = HostFixture.RepoRoot();
        Dictionary<string, string> claims = ManifestFiles(root);
        const string pending = Host + "/ErrorDialect/messages-responses-pending";
        foreach (string suffix in new[] { ".request.json", ".upstream.json", ".oracle.json", ".expected.json" })
        {
            await Assert.That(claims.ContainsKey(pending + suffix)).IsTrue().Because(pending + suffix);
        }

        foreach ((string file, string sha256) in claims.Where(pair => pair.Key.StartsWith(Host + "/", StringComparison.Ordinal)))
        {
            await Assert.That(Sha256(Path.Combine(root, file))).IsEqualTo(sha256).Because(file);
        }
    }
}
