using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class DeprecatedFieldFixtureTests
{
    [Test]
    [Arguments("AnthropicToChat")]
    [Arguments("Corpus")]
    [Arguments("S5")]
    [Timeout(10_000)]
    public async Task TranslatedRequestsNeverCarryTheLegacyOutputLimit(string tree, CancellationToken ct)
    {
        IEnumerable<(string Input, string Output)> fixtures = tree == "S5"
            ? [(Path.Combine(ScenarioDirectory(), "request.json"), Path.Combine(ScenarioDirectory(), "upstream.chat.json"))]
            : Directory.EnumerateFiles(tree == "Corpus" ? CorpusTests.SyntheticDirectory : FixtureJson.FixtureDirectory(tree),
                    "*.out.chat.json", SearchOption.AllDirectories)
                .Select(output => (InputPath(tree, output), output));

        int count = 0;
        foreach ((string input, string output) in fixtures)
        {
            var options = new JsonDocumentOptions { MaxDepth = 1024 };
            using JsonDocument source = JsonDocument.Parse(File.ReadAllBytes(input), options);
            using JsonDocument target = JsonDocument.Parse(File.ReadAllBytes(output), options);
            await Assert.That(target.RootElement.ValueKind).IsEqualTo(JsonValueKind.Object).Because(output);
            await Assert.That(target.RootElement.TryGetProperty("max_tokens", out _)).IsFalse().Because(output);
            if (source.RootElement.TryGetProperty("max_tokens", out JsonElement legacyLimit))
            {
                bool present = target.RootElement.TryGetProperty("max_completion_tokens", out JsonElement limit);
                await Assert.That(present && JsonElement.DeepEquals(limit, legacyLimit)).IsTrue().Because(output);
            }

            count++;
        }

        await Assert.That(count).IsGreaterThan(0).Because(tree);
    }

    private static string InputPath(string tree, string output) =>
        output[..^".out.chat.json".Length] + (tree == "Corpus" ? ".json" : ".in.json");

    private static string ScenarioDirectory()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
            {
                return Path.Combine(directory.FullName, "bench", "scenarios", "s5");
            }
        }

        throw new InvalidOperationException("Repository root not found from the CodecTests output directory.");
    }
}
