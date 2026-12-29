using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CliOpsProvenanceTests
{
    internal const string Goal = "0021a-cli-ops-diagnostics";
    private const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";

    [Test, Timeout(10_000)]
    public async Task FixtureManifestsPinReferenceAndHashEveryFixture(CancellationToken ct)
    {
        string root = RepositoryRoot();
        foreach (string slice in new[] { "DebugCommand", "SelfcheckCommand", "FailedPayloadDump" })
        {
            string fixtureDirectory = Path.Combine(root, "tests", "Ghcp.CodecTests", "Fixtures", slice);
            string manifest = Path.Combine(fixtureDirectory, "manifest.json");
            using JsonDocument contents = JsonDocument.Parse(await File.ReadAllBytesAsync(manifest, ct));
            await Assert.That(contents.RootElement.GetProperty("commit").GetString()).IsEqualTo(PinnedCommit).Because(slice);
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
                .IsTrue().Because(slice);
        }
    }

    [Test, Timeout(10_000)]
    public async Task EvidenceIncludesBothSmokeChecksAndAllTenCountRows(CancellationToken ct)
    {
        string evidence = EvidenceDirectory();
        string markdown = await File.ReadAllTextAsync(evidence + ".md", ct);
        await Assert.That(markdown).Contains("Goal 0021a debug and selfcheck json");
        await Assert.That(markdown).Contains("Goal 0021a dump failed responses payload");
        using JsonDocument thresholds = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(evidence, "count-thresholds.json"), ct));
        await Assert.That(thresholds.RootElement.GetArrayLength()).IsEqualTo(10);
        await Assert.That(File.Exists(Path.Combine(RepositoryRoot(), "goals", Goal + ".md"))).IsTrue();
    }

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
