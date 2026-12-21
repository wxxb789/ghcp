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
        int status = metadata.GetProperty("oracleStatus").GetInt32();
        int expectedStatus = metadata.GetProperty("expectedStatus").GetInt32();
        string? contentType = metadata.GetProperty("oracleContentType").GetString();
        string? expectedContentType = metadata.GetProperty("contentType").GetString();
        JsonElement body = ToComparable(ReadOracle(name, metadata), contentType);
        JsonElement expectedBody = ToComparable(ReadExpected(name, metadata), expectedContentType);

        JsonElement deltas = metadata.GetProperty("deltas");
        HashSet<string>? seen = deltas.GetArrayLength() > 1 ? new(StringComparer.Ordinal) : null;
        foreach (JsonElement delta in deltas.EnumerateArray())
        {
            string id = FixtureJson.RequireTranslationDeltaId(name, delta);
            string description = $"{name}: {id}";
            if (seen is not null)
            {
                await Assert.That(seen.Add(id)).IsTrue().Because($"{description}: duplicate delta");
            }

            JsonElement statusDelta = delta.GetProperty("status");
            JsonElement contentTypeDelta = delta.GetProperty("contentType");
            await Assert.That(status).IsEqualTo(statusDelta.GetProperty("from").GetInt32())
                .Because($"{description}: source status");
            await Assert.That(contentType).IsEqualTo(contentTypeDelta.GetProperty("from").GetString())
                .Because($"{description}: source media type");
            await Assert.That(FixtureJson.CanonicalEqual(body, delta.GetProperty("beforeBody"))).IsTrue()
                .Because($"{description}: source body");

            int nextStatus = statusDelta.GetProperty("to").GetInt32();
            string? nextContentType = contentTypeDelta.GetProperty("to").GetString();
            JsonElement patch = delta.GetProperty("patch");
            bool patchesBody = patch.GetArrayLength() != 0;
            JsonElement nextBody = patchesBody ? FixtureJson.ApplyPatches(body, patch) : body;
            bool changesBody = patchesBody && !FixtureJson.CanonicalEqual(body, nextBody);
            await Assert.That(changesBody).IsEqualTo(patchesBody).Because($"{description}: body patch must change the body");
            await Assert.That(changesBody || nextStatus != status || nextContentType != contentType).IsTrue()
                .Because($"{description}: delta must declare a change");

            (status, contentType, body) = (nextStatus, nextContentType, nextBody);
        }

        await Assert.That(status).IsEqualTo(expectedStatus).Because($"{name}: status after declared deltas");
        await Assert.That(contentType).IsEqualTo(expectedContentType).Because($"{name}: media type after declared deltas");
        await Assert.That(FixtureJson.CanonicalEqual(body, expectedBody)).IsTrue().Because($"{name}: body after declared deltas");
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

    private static string Format(string? contentType) => contentType switch
    {
        "application/json" => "json",
        "text/event-stream" or null => "sse",
        _ => throw new InvalidDataException($"Unsupported response fixture media type '{contentType}'"),
    };

    private static JsonElement ToComparable(byte[] bytes, string? contentType) => contentType switch
    {
        "application/json" => JsonElement.Parse(bytes),
        "text/event-stream" => FixtureJson.SseToJson(Encoding.UTF8.GetString(bytes)),
        null when bytes.Length == 0 => JsonElement.Parse("null"u8),
        _ => throw new InvalidDataException($"Unexpected response fixture body for media type '{contentType}'"),
    };
}
