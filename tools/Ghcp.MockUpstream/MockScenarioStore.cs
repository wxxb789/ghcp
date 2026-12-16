using System.Text.Json;

namespace Ghcp.MockUpstream;

public sealed class MockScenarioStore
{
    private readonly Dictionary<string, MockScenario> _scenarios;

    private MockScenarioStore(Dictionary<string, MockScenario> scenarios)
    {
        _scenarios = scenarios;
    }

    public static MockScenarioStore Load(string scenariosDirectory)
    {
        string manifestPath = Path.Combine(scenariosDirectory, "scenarios.json");

        if (!File.Exists(manifestPath))
        {
            throw new InvalidOperationException($"scenario manifest not found: {manifestPath}");
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
        var scenarios = new Dictionary<string, MockScenario>(StringComparer.Ordinal);

        foreach (JsonElement entry in document.RootElement.GetProperty("scenarios").EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString()!;
            string mode = entry.GetProperty("mode").GetString()!;
            byte[] request = File.ReadAllBytes(Path.Combine(scenariosDirectory, entry.GetProperty("request").GetString()!));
            byte[] response = File.ReadAllBytes(Path.Combine(scenariosDirectory, entry.GetProperty("response").GetString()!));
            scenarios.Add(id, new MockScenario(id, request, response, string.Equals(mode, "stream", StringComparison.Ordinal)));
        }

        return new MockScenarioStore(scenarios);
    }

    public MockScenario Require(string id) =>
        _scenarios.TryGetValue(id, out MockScenario? scenario)
            ? scenario
            : throw new InvalidOperationException($"scenario {id} is not declared in scenarios.json");
}
