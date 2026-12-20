using System.Text.Json;

namespace Ghcp.CodecTests;

internal static class AnthropicToChatResponseFixture
{
    private static string DirectoryPath => FixtureJson.FixtureDirectory("AnthropicToChat", "response");

    public static IEnumerable<string> Names(bool stream)
    {
        foreach (string path in Directory.EnumerateFiles(DirectoryPath, "*.meta.json").Order(StringComparer.Ordinal))
        {
            using JsonDocument metadata = FixtureJson.ReadDocument(path);
            JsonElement root = metadata.RootElement;
            if (root.GetProperty("requestStream").GetBoolean() == stream
                && root.GetProperty("upstreamStatus").GetInt32() is >= 200 and < 300)
            {
                yield return Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(path));
            }
        }
    }

    public static JsonDocument ReadMetadata(string name) => FixtureJson.ReadDocument(PathFor(name, "meta.json"));

    public static byte[] ReadUpstream(string name, JsonElement metadata) =>
        File.ReadAllBytes(PathFor(name, metadata.GetProperty("upstreamContentType").GetString() == "text/event-stream"
            ? "upstream.sse"
            : "upstream.json"));

    public static byte[] ReadExpected(string name, bool sse) =>
        File.ReadAllBytes(PathFor(name, sse ? "client.sse" : "client.json"));

    public static async Task AssertEffectsAsync(JsonElement metadata, List<string> effects)
    {
        JsonProperty[] expected = metadata.GetProperty("effects").EnumerateObject().ToArray();
        var actual = effects.GroupBy(effect => effect, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        await Assert.That(actual.Count).IsEqualTo(expected.Length);
        foreach (JsonProperty property in expected)
        {
            await Assert.That(actual.GetValueOrDefault(property.Name)).IsEqualTo(property.Value.GetInt32()).Because(property.Name);
        }
    }

    private static string PathFor(string name, string suffix) => Path.Combine(DirectoryPath, $"{name}.{suffix}");
}
