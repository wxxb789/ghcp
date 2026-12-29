using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CliReleaseProvenanceTests
{
    internal const string Goal = "0021b-claude-code-release";

    internal const string FixtureSlice = "ClaudeCodeLaunchLine";

    private const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";

    [Test, Timeout(10_000)]
    public async Task FixtureManifestsPinReferenceAndHashEveryFixture(CancellationToken ct)
    {
        string root = RepositoryRoot();
        string fixtureDirectory = Path.Combine(root, "tests", "Ghcp.CodecTests", "Fixtures", FixtureSlice);
        string manifest = Path.Combine(fixtureDirectory, "manifest.json");
        using JsonDocument contents = JsonDocument.Parse(await File.ReadAllBytesAsync(manifest, ct));
        await Assert.That(contents.RootElement.GetProperty("commit").GetString()).IsEqualTo(PinnedCommit);
        var claimed = new List<string>();
        foreach (JsonElement file in contents.RootElement.GetProperty("files").EnumerateArray())
        {
            string path = file.GetProperty("path").GetString()!;
            claimed.Add(path);
            using FileStream stream = File.OpenRead(Path.Combine(root, path));
            byte[] hash = await SHA256.HashDataAsync(stream, ct);
            await Assert.That(Convert.ToHexStringLower(hash)).IsEqualTo(file.GetProperty("sha256").GetString()).Because(path);
        }

        string[] fixtures = [.. Directory.EnumerateFiles(fixtureDirectory).Where(path => path != manifest)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))];
        await Assert.That(claimed.Order(StringComparer.Ordinal).SequenceEqual(fixtures.Order(StringComparer.Ordinal)))
            .IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task OracleProvenancePinsReferenceAndMatchesCommittedFixtures(CancellationToken ct)
    {
        string root = RepositoryRoot();
        string probes = Path.Combine(EvidenceDirectory(), "probes");
        using JsonDocument manifest = JsonDocument.Parse(
            await File.ReadAllBytesAsync(Path.Combine(probes, "claude-code-oracle.manifest.json"), ct));
        JsonElement entry = manifest.RootElement;
        await Assert.That(entry.GetProperty("commit").GetString()).IsEqualTo(PinnedCommit);
        await Assert.That(entry.GetProperty("clean").GetBoolean()).IsTrue();
        string[] sources = [.. entry.GetProperty("sources").EnumerateObject().Select(static source => source.Name)];
        await Assert.That(sources).Contains("src/start.ts");
        await Assert.That(sources).Contains("src/cli/shell.ts");
        foreach (JsonProperty source in entry.GetProperty("sources").EnumerateObject())
        {
            string hash = source.Value.GetProperty("sha256").GetString()!;
            await Assert.That(hash.Length == 64 && hash.All(static character => character is >= '0' and <= '9' or >= 'a' and <= 'f'))
                .IsTrue().Because(source.Name);
        }

        foreach (JsonProperty file in entry.GetProperty("files").EnumerateObject())
        {
            string path = Path.Combine(root, file.Name);
            await Assert.That(File.Exists(path)).IsTrue().Because(file.Name);
            await Assert.That(Sha256(path)).IsEqualTo(file.Value.GetProperty("sha256").GetString()).Because(file.Name);
        }

        string[] smoke = ["Goal 0021b claude code launch line", "Goal 0021b release archive"];
        string markdown = await File.ReadAllTextAsync(EvidenceDirectory() + ".md", ct);
        foreach (string name in smoke)
        {
            await Assert.That(markdown).Contains(name);
        }

        using JsonDocument thresholds = JsonDocument.Parse(
            await File.ReadAllBytesAsync(Path.Combine(EvidenceDirectory(), "count-thresholds.json"), ct));
        await Assert.That(thresholds.RootElement.GetArrayLength()).IsEqualTo(9);
        await Assert.That(File.Exists(Path.Combine(root, "goals", Goal + ".md"))).IsTrue();
    }

    private static string Sha256(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    internal static string EvidenceDirectory() => Path.Combine(RepositoryRoot(), "docs", "evidence", Goal);

    internal static string RepositoryRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Ghcp.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found above the test output.");
    }
}
