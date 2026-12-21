using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class ResponsesDeprecatedFieldTests
{
    [Test, Timeout(10_000)]
    public async Task NoResponsesFixtureCarriesADeprecatedField(CancellationToken ct)
    {
        string root = FindRepoRoot();
        string fixtureDir = Path.Combine(root, "tests", "Ghcp.CodecTests", "Fixtures", "CopilotResponsesWire");
        string[] files = Directory.GetFiles(fixtureDir, "*.out.responses.json", SearchOption.TopDirectoryOnly);
        await Assert.That(files.Length).IsGreaterThanOrEqualTo(40);
        foreach (string file in files)
        {
            await AssertNoDeprecatedFieldsAsync(file, ct);
        }

        await AssertNoDeprecatedFieldsAsync(
            Path.Combine(root, "bench", "scenarios", "s7", "upstream.responses.json"),
            ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MaxTokensUnknownKeyIsNotTreatedAsDeprecated(CancellationToken ct)
    {
        string path = Path.Combine(
            FindRepoRoot(),
            "tests",
            "Ghcp.CodecTests",
            "Fixtures",
            "CopilotResponsesWire",
            "legacy-max-tokens-forwarded.out.responses.json");
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(path, ct));
        await Assert.That(document.RootElement.GetProperty("max_tokens").GetInt32()).IsEqualTo(123);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static async Task AssertNoDeprecatedFieldsAsync(string path, CancellationToken ct)
    {
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(path, ct));
        JsonElement root = document.RootElement;
        await Assert.That(root.TryGetProperty("prompt_cache_retention", out _)).IsFalse().Because(path);
        await Assert.That(root.TryGetProperty("prompt", out _)).IsFalse().Because(path);
        if (root.TryGetProperty("reasoning", out JsonElement reasoning) && reasoning.ValueKind == JsonValueKind.Object)
        {
            await Assert.That(reasoning.TryGetProperty("generate_summary", out _)).IsFalse().Because(path);
        }

        if (root.TryGetProperty("tools", out JsonElement tools) && tools.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement tool in tools.EnumerateArray())
            {
                if (tool.ValueKind == JsonValueKind.Object)
                {
                    await Assert.That(tool.TryGetProperty("connector_id", out _)).IsFalse().Because(path);
                }
            }
        }
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
