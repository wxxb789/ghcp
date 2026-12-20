using System.Text;
using System.Text.Json;

namespace Ghcp.CodecTests;

internal static class AnthropicToChatResponseFixture
{
    private static string DirectoryPath => FixtureJson.FixtureDirectory("AnthropicToChat", "response");

    public static IEnumerable<string> AllNames()
    {
        foreach (string path in Directory.EnumerateFiles(DirectoryPath, "*.meta.json").Order(StringComparer.Ordinal))
        {
            yield return Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(path));
        }
    }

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

    public static byte[] ReadExpected(string name, JsonElement metadata) =>
        File.ReadAllBytes(PathFor(name, $"client.{Format(metadata.GetProperty("contentType").GetString())}"));

    public static byte[] ReadOracle(string name, JsonElement metadata) =>
        File.ReadAllBytes(PathFor(name, $"oracle.{Format(metadata.GetProperty("oracleContentType").GetString())}"));

    public static async Task AssertOracleDeltasMatchClientAsync(string name, JsonElement metadata)
    {
        JsonElement oracle = ToComparable(
            Encoding.UTF8.GetString(ReadOracle(name, metadata)),
            metadata.GetProperty("oracleContentType").GetString());
        JsonElement client = ToComparable(
            Encoding.UTF8.GetString(ReadExpected(name, metadata)),
            metadata.GetProperty("contentType").GetString());
        JsonElement deltas = metadata.GetProperty("deltas");
        JsonElement patched = FixtureJson.ApplyDeltaPatches(oracle, deltas);
        await Assert.That(FixtureJson.CanonicalEqual(patched, client)).IsTrue()
            .Because($"{name}: oracle patched {FixtureJson.CanonicalText(patched)} expected {FixtureJson.CanonicalText(client)}");

        int oracleStatus = metadata.GetProperty("oracleStatus").GetInt32();
        int expectedStatus = metadata.GetProperty("expectedStatus").GetInt32();
        await Assert.That(oracleStatus != expectedStatus && deltas.GetArrayLength() == 0).IsFalse()
            .Because($"{name}: expectedStatus {expectedStatus} differs from oracleStatus {oracleStatus} without a declared delta");
    }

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

    private static string Format(string? contentType) => contentType == "application/json" ? "json" : "sse";

    private static JsonElement ToComparable(string text, string? contentType)
    {
        if (contentType == "application/json")
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }

        return FixtureJson.SseToJson(text);
    }
}
