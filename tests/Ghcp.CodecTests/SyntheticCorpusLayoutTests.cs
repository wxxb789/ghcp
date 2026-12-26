using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The synthetic tree is self-contained: every case under `messages/synthetic/` declares `source: "synthetic"`,
/// and no case outside it claims that source.
/// </summary>
public sealed class SyntheticCorpusLayoutTests
{
    [Test, Timeout(10_000)]
    public async Task EveryMetadataFileDeclaresSyntheticSource(CancellationToken ct)
    {
        string[] files = Directory.GetFiles(CorpusTests.SyntheticDirectory, "*.meta.json", SearchOption.AllDirectories);
        await Assert.That(files.Length).IsGreaterThan(0);

        foreach (string file in files)
        {
            await Assert.That(SourceOf(file)).IsEqualTo("synthetic").Because(file);
        }
    }

    [Test, Timeout(10_000)]
    public async Task SyntheticCasesLiveOnlyUnderMessagesSynthetic(CancellationToken ct)
    {
        const string suffix = ".meta.json";
        string root = FixtureJson.FixtureDirectory("Corpus");
        string synthetic = Path.GetFullPath(CorpusTests.SyntheticDirectory);
        string syntheticPrefix = synthetic + Path.DirectorySeparatorChar;
        string[] files = Directory.GetFiles(root, "*" + suffix, SearchOption.AllDirectories);
        await Assert.That(files.Length).IsGreaterThan(0);

        foreach (string file in files)
        {
            bool insideSynthetic = Path.GetFullPath(file).StartsWith(syntheticPrefix, StringComparison.Ordinal);
            await Assert.That(SourceOf(file) == "synthetic")
                .IsEqualTo(insideSynthetic)
                .Because(Path.GetRelativePath(root, file));
        }

        // Every committed file under messages/synthetic belongs to a case whose metadata file sits beside it.
        foreach (string file in Directory.GetFiles(synthetic, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file);
            string name = Path.GetFileName(file);
            string? caseName = CaseName(name);
            await Assert.That(caseName).IsNotNull().Because(relative);
            string metadata = Path.Combine(Path.GetDirectoryName(file)!, caseName + suffix);
            await Assert.That(File.Exists(metadata)).IsTrue().Because(relative);
        }
    }

    private static string? CaseName(string fileName)
    {
        foreach (string suffix in new[] { ".meta.json", ".oracle.json", ".out.chat.json", ".json" })
        {
            if (fileName.EndsWith(suffix, StringComparison.Ordinal))
            {
                return fileName[..^suffix.Length];
            }
        }

        return null;
    }

    private static string? SourceOf(string file)
    {
        using JsonDocument metadata = FixtureJson.ReadDocument(file);
        return metadata.RootElement.TryGetProperty("source", out JsonElement label) ? label.GetString() : null;
    }
}
