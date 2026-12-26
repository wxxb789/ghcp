using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>Canonical JSON, RFC 6902 patches, SSE event lists and fixture paths for the 0005 oracle fixtures.</summary>
public static class FixtureJson
{
    private static readonly JsonDocumentOptions FixtureDepth = new() { MaxDepth = 1032 };
    internal static readonly HashSet<string> AllowedTranslationDeltas =
    [
        "chat-token-field", "legacy-upgrade", "lossy-counted", "messages-chat-no-choices",
        "messages-family-native", "messages-duplicate-keys", "messages-invalid-utf8",
        "messages-content-type", "diagnostic-headers", "runtime-error-message", "tokenizer",
        "messages-schema-precision",
        "messages-responses-stream-json-error", "messages-responses-stream-shape-error",
    ];

    internal static string RequireTranslationDeltaId(string name, JsonElement delta)
    {
        string? id = delta.GetProperty("id").GetString();
        return id is not null && AllowedTranslationDeltas.Contains(id)
            ? id
            : throw new InvalidDataException($"{name}: unknown translation delta '{id}'");
    }

    public static string FixtureDirectory(params string[] parts) =>
        Path.Combine([AppContext.BaseDirectory, "Fixtures", .. parts]);

    public static JsonDocument ReadDocument(string path) =>
        JsonDocument.Parse(File.ReadAllText(path), FixtureDepth);

    public static bool CanonicalEqual(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != right.ValueKind)
        {
            return false;
        }

        switch (left.ValueKind)
        {
            case JsonValueKind.Object:
                {
                    Dictionary<string, JsonElement> leftProperties;
                    Dictionary<string, JsonElement> rightProperties;
                    try
                    {
                        leftProperties = left.EnumerateObject().ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
                        rightProperties = right.EnumerateObject().ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
                    }
                    catch (InvalidOperationException)
                    {
                        // An escaped unpaired surrogate in a property name cannot be materialized as UTF-16 by JsonDocument.
                        return CanonicalObjectEqual(left, right);
                    }

                    if (leftProperties.Count != rightProperties.Count)
                    {
                        return false;
                    }

                    foreach ((string name, JsonElement value) in leftProperties)
                    {
                        if (!rightProperties.TryGetValue(name, out JsonElement other) || !CanonicalEqual(value, other))
                        {
                            return false;
                        }
                    }

                    return true;
                }

            case JsonValueKind.Array:
                {
                    if (left.GetArrayLength() != right.GetArrayLength())
                    {
                        return false;
                    }

                    for (int index = 0; index < left.GetArrayLength(); index++)
                    {
                        if (!CanonicalEqual(left[index], right[index]))
                        {
                            return false;
                        }
                    }

                    return true;
                }

            case JsonValueKind.Number:
                {
                    if (!left.TryGetDouble(out double leftNumber) || !right.TryGetDouble(out double rightNumber))
                    {
                        return string.Equals(left.GetRawText(), right.GetRawText(), StringComparison.Ordinal);
                    }

                    return leftNumber.Equals(rightNumber) || leftNumber == rightNumber;
                }

            case JsonValueKind.String:
                try
                {
                    return string.Equals(left.GetString(), right.GetString(), StringComparison.Ordinal);
                }
                catch (InvalidOperationException)
                {
                    // The passthrough fixture requires these escapes to be byte-identical.
                    return left.GetRawText() == right.GetRawText();
                }
            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Null:
                return true;
            default:
                return false;
        }
    }

    private static bool CanonicalObjectEqual(JsonElement left, JsonElement right)
    {
        Dictionary<string, string> leftMembers = ReadObjectMembers(left);
        Dictionary<string, string> rightMembers = ReadObjectMembers(right);
        if (leftMembers.Count != rightMembers.Count)
        {
            return false;
        }

        foreach ((string name, string raw) in leftMembers)
        {
            if (!rightMembers.TryGetValue(name, out string? otherRaw))
            {
                return false;
            }

            using JsonDocument leftValue = JsonDocument.Parse(raw, FixtureDepth);
            using JsonDocument rightValue = JsonDocument.Parse(otherRaw, FixtureDepth);
            if (!CanonicalEqual(leftValue.RootElement, rightValue.RootElement))
            {
                return false;
            }
        }

        return true;
    }

    private static Dictionary<string, string> ReadObjectMembers(JsonElement element)
    {
        byte[] json = Encoding.UTF8.GetBytes(element.GetRawText());
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = FixtureDepth.MaxDepth });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new InvalidOperationException("Expected a JSON object.");
        }

        var members = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            string name = JsonWireString.Decode(ref reader);
            reader.Read();
            int start = (int)reader.TokenStartIndex;
            reader.Skip();
            int end = (int)reader.BytesConsumed;
            if (!members.TryAdd(name, Encoding.UTF8.GetString(json, start, end - start)))
            {
                throw new InvalidOperationException("Duplicate JSON property name.");
            }
        }

        return members;
    }

    public static bool CanonicalEqual(string leftJson, string rightJson)
    {
        using JsonDocument left = JsonDocument.Parse(leftJson);
        using JsonDocument right = JsonDocument.Parse(rightJson);
        return CanonicalEqual(left.RootElement, right.RootElement);
    }

    public static string CanonicalText(JsonElement element) =>
        CanonicalNodeText(JsonNode.Parse(element.GetRawText())!);

    public static string CanonicalText(string json) =>
        CanonicalNodeText(JsonNode.Parse(json)!);

    private static string CanonicalNodeText(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            var sorted = obj.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToList();
            return "{" + string.Join(",", sorted.Select(pair => "\"" + pair.Key.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\":" + (pair.Value is null ? "null" : CanonicalNodeText(pair.Value)))) + "}";
        }

        if (node is JsonArray array)
        {
            return "[" + string.Join(",", array.Select(item => item is null ? "null" : CanonicalNodeText(item))) + "]";
        }

        if (node is JsonValue value && value.TryGetValue(out JsonElement element))
        {
            if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out double number))
            {
                if (number == 0)
                {
                    return "0";
                }

                return number.ToString("R", CultureInfo.InvariantCulture);
            }

            return element.GetRawText();
        }

        return node.ToJsonString();
    }

    public static JsonElement ApplyPatches(JsonElement document, JsonElement patches)
    {
        foreach (JsonElement patch in patches.EnumerateArray())
        {
            string op = patch.GetProperty("op").GetString()!;
            if (op is not ("add" or "replace" or "remove"))
            {
                throw new InvalidOperationException($"unsupported patch op {op}");
            }

            string[] segments = ParsePointer(patch.GetProperty("path").GetString()!);
            JsonElement value = op == "remove" ? default : patch.GetProperty("value");
            if (segments.Length == 0)
            {
                if (op == "remove")
                {
                    throw new InvalidOperationException($"unsupported root patch op {op}");
                }

                document = value;
                continue;
            }

            // Write untouched values raw, including invalid UTF-16 code units encoded as valid
            // JSON escapes. JsonNode's string serialization is not an independent lossless carrier.
            var output = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions { MaxDepth = FixtureDepth.MaxDepth }))
            {
                WritePatched(writer, document, segments, op, value);
            }

            using JsonDocument result = JsonDocument.Parse(output.WrittenMemory, FixtureDepth);
            document = result.RootElement.Clone();
        }

        return document.Clone();
    }

    private static void WritePatched(Utf8JsonWriter writer, JsonElement document, ReadOnlySpan<string> segments, string op, JsonElement value)
    {
        string target = segments[0];
        bool leaf = segments.Length == 1;
        if (document.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            bool found = false;
            foreach (JsonProperty property in document.EnumerateObject())
            {
                if (!property.NameEquals(target))
                {
                    writer.WritePropertyName(property.Name);
                    WriteRaw(writer, property.Value);
                    continue;
                }

                found = true;
                if (!leaf || op != "remove")
                {
                    writer.WritePropertyName(property.Name);
                    if (leaf)
                    {
                        WriteRaw(writer, value);
                    }
                    else
                    {
                        WritePatched(writer, property.Value, segments[1..], op, value);
                    }
                }
            }

            if (!found)
            {
                if (!leaf)
                {
                    throw new InvalidOperationException($"missing patch property {target}");
                }

                if (op != "remove")
                {
                    writer.WritePropertyName(target);
                    WriteRaw(writer, value);
                }
            }

            writer.WriteEndObject();
        }
        else if (document.ValueKind == JsonValueKind.Array)
        {
            bool insert = leaf && op == "add";
            int count = document.GetArrayLength();
            int targetIndex = target == "-" && insert
                ? count
                : int.Parse(target, NumberStyles.None, CultureInfo.InvariantCulture);
            if (targetIndex > count || (targetIndex == count && !insert))
            {
                throw new InvalidOperationException($"missing patch index {target}");
            }

            writer.WriteStartArray();
            int index = 0;
            foreach (JsonElement item in document.EnumerateArray())
            {
                if (index++ != targetIndex)
                {
                    WriteRaw(writer, item);
                }
                else if (!leaf)
                {
                    WritePatched(writer, item, segments[1..], op, value);
                }
                else
                {
                    if (op != "remove")
                    {
                        WriteRaw(writer, value);
                    }

                    if (insert)
                    {
                        WriteRaw(writer, item);
                    }
                }
            }

            if (targetIndex == count)
            {
                WriteRaw(writer, value);
            }

            writer.WriteEndArray();
        }
        else
        {
            throw new InvalidOperationException($"cannot apply {op} to a non-container at {target}");
        }
    }

    private static void WriteRaw(Utf8JsonWriter writer, JsonElement element) =>
        writer.WriteRawValue(element.GetRawText(), skipInputValidation: true);

    public static JsonElement ApplyDeltaPatches(JsonElement document, JsonElement deltas)
    {
        JsonElement current = document;
        foreach (JsonElement delta in deltas.EnumerateArray())
        {
            current = ApplyPatches(current, delta.GetProperty("patch"));
        }

        return current;
    }

    private static string[] ParsePointer(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return [];
        }

        if (path[0] != '/')
        {
            throw new InvalidOperationException("bad JSON pointer " + path);
        }

        return path[1..]
            .Split('/')
            .Select(segment => segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal))
            .ToArray();
    }

    public static List<(string? Id, string? Event, string Data)> ParseSse(string text)
    {
        var events = new List<(string? Id, string? Event, string Data)>();
        string? id = null;
        string? eventName = null;
        var dataLines = new List<string>();
        using var reader = new StringReader(text);
        while (true)
        {
            string? line = reader.ReadLine();
            if (line is null)
            {
                if (dataLines.Count > 0 || id is not null || eventName is not null)
                {
                    events.Add((id, eventName, string.Join('\n', dataLines)));
                }

                break;
            }

            if (line.Length == 0)
            {
                if (dataLines.Count > 0)
                {
                    events.Add((id, eventName, string.Join('\n', dataLines)));
                }

                id = null;
                eventName = null;
                dataLines.Clear();
                continue;
            }

            if (line[0] == ':')
            {
                continue;
            }

            int colon = line.IndexOf(':');
            string field = colon >= 0 ? line[..colon] : line;
            string value = colon >= 0 ? line[(colon + 1)..] : string.Empty;
            if (value.StartsWith(' '))
            {
                value = value[1..];
            }

            if (field == "id")
            {
                id = value;
            }
            else if (field == "event")
            {
                eventName = value;
            }
            else if (field == "data")
            {
                dataLines.Add(value);
            }
        }

        return events;
    }

    public static bool SseEqual(string left, string right)
    {
        List<(string? Id, string? Event, string Data)> leftEvents = ParseSse(left);
        List<(string? Id, string? Event, string Data)> rightEvents = ParseSse(right);
        if (leftEvents.Count != rightEvents.Count)
        {
            return false;
        }

        for (int index = 0; index < leftEvents.Count; index++)
        {
            if (!string.Equals(leftEvents[index].Id, rightEvents[index].Id, StringComparison.Ordinal)
                || !string.Equals(leftEvents[index].Event, rightEvents[index].Event, StringComparison.Ordinal))
            {
                return false;
            }

            string leftData = leftEvents[index].Data;
            string rightData = rightEvents[index].Data;
            if (TryParseJson(leftData, out JsonDocument? leftDocument))
            {
                using (leftDocument)
                {
                    if (TryParseJson(rightData, out JsonDocument? rightDocument))
                    {
                        using (rightDocument)
                        {
                            if (CanonicalEqual(leftDocument.RootElement, rightDocument.RootElement))
                            {
                                continue;
                            }
                        }
                    }
                }
            }

            if (!string.Equals(leftData, rightData, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public static string DescribeSse(string text) =>
        "[" + string.Join(", ", ParseSse(text).Select(item => $"(id={item.Id ?? "null"}, event={item.Event ?? "null"}, data={item.Data})")) + "]";

    public static JsonElement SseToJson(string text)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach ((string? id, string? eventName, string data) in ParseSse(text))
            {
                writer.WriteStartObject();
                if (id is not null)
                {
                    writer.WriteString("id", id);
                }

                if (eventName is not null)
                {
                    writer.WriteString("event", eventName);
                }

                writer.WritePropertyName("data");
                if (TryParseJson(data, out JsonDocument? parsed))
                {
                    using (parsed)
                    {
                        writer.WriteRawValue(data, skipInputValidation: true);
                    }
                }
                else
                {
                    writer.WriteStringValue(data);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        using JsonDocument document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private static bool TryParseJson(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out JsonDocument? document)
    {
        try
        {
            document = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            document = null;
            return false;
        }
    }

    public static string EscapeForMessage(string text) =>
        text.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
}
