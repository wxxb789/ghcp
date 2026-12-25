using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The corpus tree layout: recorded and synthetic cases live under their own folders, capture inputs
/// under `capture/`, and every `meta.json` names the kind it belongs to.
/// </summary>
public sealed class CorpusLayoutTests
{
    private static readonly string[] LayoutPrefixes =
    [
        "capture/",
        "messages/synthetic/",
        "messages/claude-code/",
        "count_tokens/claude-code/",
    ];

    [Test, Timeout(10_000)]
    public async Task FilesAreOnlyUnderLayoutFolders(CancellationToken ct)
    {
        string root = FixtureJson.FixtureDirectory("Corpus");
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        await Assert.That(files.Length).IsGreaterThan(0);

        foreach (string file in files)
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            bool layoutFile = LayoutPrefixes.Any(prefix => relative.StartsWith(prefix, StringComparison.Ordinal));
            // The manifest and the run's own counter file are the two root files the capture publishes.
            bool manifest = relative is "corpus-manifest.json" or "ignored.json";
            await Assert.That(layoutFile || manifest).IsTrue().Because(relative);

            if (!layoutFile)
            {
                continue;
            }

            string name = Path.GetFileName(relative);
            bool jsonLike = name.EndsWith(".json", StringComparison.Ordinal)
                || name.EndsWith(".jsonl", StringComparison.Ordinal)
                || name.EndsWith(".md", StringComparison.Ordinal)
                || name.EndsWith(".png", StringComparison.Ordinal)
                || name.EndsWith(".txt", StringComparison.Ordinal);
            await Assert.That(jsonLike).IsTrue().Because(relative);
        }
    }

    [Test, Timeout(10_000)]
    public async Task SyntheticMetadataDeclaresSyntheticSource(CancellationToken ct)
    {
        string[] files = Directory.GetFiles(CorpusTests.SyntheticDirectory, "*.meta.json", SearchOption.AllDirectories);
        await Assert.That(files.Length).IsGreaterThan(0);
        await AssertSource(files, "synthetic");
    }

    [Test, Timeout(10_000)]
    public async Task ClaudeCodeMetadataDeclaresClaudeCodeSource(CancellationToken ct)
    {
        string directory = Path.Combine(FixtureJson.FixtureDirectory("Corpus"), "messages", "claude-code");
        string[] files = Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*.meta.json", SearchOption.AllDirectories)
            : [];

        await AssertSource(files, "claude-code");

        // The manifest is the single home of provenance: its recorded count equals the committed request files.
        string manifest = Path.Combine(FixtureJson.FixtureDirectory("Corpus"), "corpus-manifest.json");
        if (!File.Exists(manifest))
        {
            return;
        }

        int requests = Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*.json", SearchOption.AllDirectories)
                .Count(static file => !Path.GetFileName(file).Contains(".meta.", StringComparison.Ordinal)
                    && !Path.GetFileName(file).Contains(".oracle.", StringComparison.Ordinal)
                    && !Path.GetFileName(file).Contains(".out.", StringComparison.Ordinal))
            : 0;

        using JsonDocument document = FixtureJson.ReadDocument(manifest);
        int recorded = document.RootElement.GetProperty("counts").GetProperty("messages/claude-code").GetInt32();
        await Assert.That(recorded).IsEqualTo(requests);
    }

    private static async Task AssertSource(string[] files, string expected)
    {
        foreach (string file in files)
        {
            using JsonDocument metadata = FixtureJson.ReadDocument(file);
            string? source = metadata.RootElement.TryGetProperty("source", out JsonElement label) ? label.GetString() : null;
            await Assert.That(source).IsEqualTo(expected).Because(file);
        }
    }
}
