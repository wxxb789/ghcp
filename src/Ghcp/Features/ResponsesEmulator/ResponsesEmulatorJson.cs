using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ghcp.Features.ResponsesEmulator;

/// <summary>JSON node helpers for the emulator store and request seams.</summary>
internal static class ResponsesEmulatorJson
{
    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        MaxDepth = 1024,
    };

    internal static JsonNode? Parse(ReadOnlyMemory<byte> utf8) =>
        JsonNode.Parse(utf8.Span, documentOptions: ParseOptions);

    internal static JsonNode? Parse(string json) =>
        JsonNode.Parse(json, documentOptions: ParseOptions);

    internal static JsonObject ParseObject(ReadOnlyMemory<byte> utf8) =>
        Parse(utf8) as JsonObject ?? throw new JsonException("expected a JSON object");

    internal static byte[] Serialize(JsonNode? node) =>
        Encoding.UTF8.GetBytes(node?.ToJsonString() ?? "null");

    internal static JsonObject CloneObject(JsonObject value) => (JsonObject)value.DeepClone();

    internal static JsonArray CloneArray(JsonArray value) => (JsonArray)value.DeepClone();

    internal static T CloneNode<T>(T value)
        where T : JsonNode => (T)value.DeepClone();

    internal static void Add(JsonArray array, JsonNode? value) =>
        ((IList<JsonNode?>)array).Add(value);

    internal static string RequiredString(JsonObject value, string property)
    {
        if (TryGetString(value[property], out string? text) && text is not null)
        {
            return text;
        }

        throw new InvalidOperationException($"response.{property} must be a string");
    }

    internal static bool TryGetString(JsonNode? node, out string? value)
    {
        if (node is JsonValue jsonValue && jsonValue.GetValueKind() == JsonValueKind.String)
        {
            value = jsonValue.GetValue<string>();
            return true;
        }

        value = null;
        return false;
    }

    internal static bool TryConversationId(JsonObject conversation, out string? id)
    {
        id = null;
        if (characterId(conversation) is { Length: > 0 } value)
        {
            id = value;
            return true;
        }

        return false;

        static string? characterId(JsonObject obj) =>
            TryGetString(obj["id"], out string? text) ? text : null;
    }

    internal static JsonObject ReadObject(JsonObject root, string property) =>
        root[property] as JsonObject ?? new JsonObject();

    internal static JsonNode? CloneNodeOrNull(JsonNode? node) => node?.DeepClone();
}
