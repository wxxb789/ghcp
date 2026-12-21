using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class ResponsesFixtureModelIdTests
{
    private static readonly string[] FixtureRoots =
    [
        "tests/Ghcp.CodecTests/Fixtures/CopilotResponsesWire",
        "tests/Ghcp.CodecTests/Fixtures/OpenAiResponsesProtocol",
        "tests/Ghcp.HostTests/Fixtures/ResponsesResources",
        "bench/scenarios/s7",
    ];

    private static readonly HashSet<string> NonJsonFixtures = new(StringComparer.Ordinal)
    {
        // This oracle fixture stores a deliberately non-JSON upstream HTML body under a .json name.
        "tests/Ghcp.CodecTests/Fixtures/CopilotResponsesWire/response/nonstream-nonjson.upstream.json",
    };

    [Test, Timeout(10_000)]
    public async Task NoFixtureJsonStringOrPropertyNameViolatesModelIdRule(CancellationToken ct)
    {
        string root = FindRepoRoot();
        var failures = new List<string>();
        int checkedFiles = 0;
        int checkedStrings = 0;

        foreach (string fixtureRoot in FixtureRoots)
        {
            string fullRoot = Path.Combine(root, fixtureRoot);
            int filesInRoot = 0;
            IEnumerable<string> files = Directory.EnumerateFiles(fullRoot, "*", SearchOption.AllDirectories)
                .Where(path => path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal);
            foreach (string path in files)
            {
                filesInRoot++;
                checkedFiles++;
                string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                try
                {
                    using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
                    (List<string> violations, int strings) = Scan(document.RootElement, relative);
                    checkedStrings += strings;
                    failures.AddRange(violations);
                }
                catch (JsonException ex)
                {
                    if (!NonJsonFixtures.Contains(relative))
                    {
                        failures.Add($"{relative}: invalid JSON: {ex.Message}");
                    }
                }
            }

            await Assert.That(filesInRoot).IsGreaterThan(0).Because(fixtureRoot);
        }

        await Assert.That(checkedFiles).IsGreaterThan(0);
        await Assert.That(checkedStrings).IsGreaterThan(0);
        await Assert.That(failures.Count).IsEqualTo(0).Because(string.Join("\n", failures));
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task PlantedViolationsFireAndCleanValuesPass(CancellationToken ct)
    {
        const string json = """{"gpt-5-tool":true,"items":["gpt-4.1","gpt5-turbo","model-codex","Codex-style","gpt_5","max_tokens"]}""";
        using JsonDocument document = JsonDocument.Parse(json);
        (List<string> violations, int strings) = Scan(document.RootElement, "planted.json");

        string[] expected =
        [
            "planted.json: property gpt-5-tool",
            "planted.json: string gpt5-turbo",
            "planted.json: string model-codex",
        ];
        await Assert.That(violations.SequenceEqual(expected)).IsTrue().Because(string.Join("; ", violations));
        await Assert.That(strings).IsEqualTo(6);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static (List<string> Violations, int Strings) Scan(JsonElement root, string location)
    {
        var violations = new List<string>();
        int strings = 0;
        Walk(root, location, violations, ref strings);
        return (violations, strings);
    }

    private static void Walk(JsonElement element, string location, List<string> violations, ref int strings)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (Violates(property.Name))
                    {
                        violations.Add($"{location}: property {property.Name}");
                    }

                    Walk(property.Value, location, violations, ref strings);
                }

                break;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    Walk(item, location, violations, ref strings);
                }

                break;
            case JsonValueKind.String:
                strings++;
                string value = element.GetString()!;
                if (Violates(value))
                {
                    violations.Add($"{location}: string {value}");
                }

                break;
        }
    }

    private static bool Violates(string value) =>
        value.StartsWith("gpt-5", StringComparison.Ordinal)
        || value.StartsWith("gpt5", StringComparison.Ordinal)
        || value.EndsWith("-codex", StringComparison.Ordinal);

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
