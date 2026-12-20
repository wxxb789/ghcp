using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class SyntheticCorpusLayoutTests
{
    [Test, Timeout(10_000)]
    public async Task FilesAreOnlyUnderMessagesSynthetic(CancellationToken ct)
    {
        string root = FixtureJson.FixtureDirectory("Corpus");
        var synthetic = Directory.EnumerateFiles(CorpusTests.SyntheticDirectory, "*", SearchOption.AllDirectories)
            .ToHashSet(StringComparer.Ordinal);
        await Assert.That(synthetic.Count).IsGreaterThan(0);
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            await Assert.That(synthetic.Contains(file)).IsTrue().Because(Path.GetRelativePath(root, file));
        }
    }

    [Test, Timeout(10_000)]
    public async Task EveryMetadataFileDeclaresSyntheticSource(CancellationToken ct)
    {
        string[] files = Directory.GetFiles(CorpusTests.SyntheticDirectory, "*.meta.json", SearchOption.AllDirectories);
        await Assert.That(files.Length).IsGreaterThan(0);
        foreach (string file in files)
        {
            using JsonDocument metadata = FixtureJson.ReadDocument(file);
            string? source = metadata.RootElement.TryGetProperty("source", out JsonElement label) ? label.GetString() : null;
            await Assert.That(source).IsEqualTo("synthetic").Because(file);
        }
    }
}
