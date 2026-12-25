using static Ghcp.CodecTests.TranslationOracleFiles;

namespace Ghcp.HostTests;

public sealed class TranslationOracleProvenanceHostTests
{
    [Test, Timeout(10_000)]
    public async Task HostOracleFixturesMatchManifests(CancellationToken ct)
    {
        string root = HostFixture.RepoRoot();
        Dictionary<string, string> claims = ManifestFiles(root);
        // The pending Responses rejection is retired: the translated cell serves those requests.
        const string pending = Host + "/ErrorDialect/messages-responses-pending";
        foreach (string suffix in new[] { ".request.json", ".upstream.json", ".oracle.json", ".expected.json" })
        {
            await Assert.That(File.Exists(Path.Combine(root, pending + suffix))).IsFalse().Because(pending + suffix);
            await Assert.That(claims.ContainsKey(pending + suffix)).IsFalse().Because(pending + suffix);
        }

        foreach ((string file, string sha256) in claims.Where(pair => pair.Key.StartsWith(Host + "/", StringComparison.Ordinal)))
        {
            await Assert.That(Sha256(Path.Combine(root, file))).IsEqualTo(sha256).Because(file);
        }
    }
}
