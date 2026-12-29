using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Ghcp.MockUpstream;

/// <summary>
/// M2(c) instrumentation: embeds a same-host monotonic send timestamp in a designated text
/// field of each SSE event. The marker is fixed width so stamping never changes the payload
/// length; load clients read it and equivalence strips it before comparing returned bytes.
/// </summary>
public static class MockEventStamper
{
    public const string MarkerPrefix = "[[ghcp-send=";
    public const string MarkerSuffix = "]]";
    public const int TicksDigits = 20;

    private static readonly string[][] ChatPaths =
    [
        ["choices", "0", "delta", "content"],
        ["choices", "0", "delta", "reasoning_text"],
        ["choices", "0", "delta", "tool_calls", "0", "function", "arguments"],
    ];

    private static readonly string[][] MessagesPaths =
    [
        ["delta", "text"],
        ["delta", "thinking"],
        ["delta", "partial_json"],
    ];

    private static readonly string[][] ResponsesPaths =
    [
        ["delta"],
        ["text"],
    ];

    public static string Marker(long ticks) =>
        MarkerPrefix + ticks.ToString("D" + TicksDigits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) + MarkerSuffix;

    public static byte[] StampFrame(byte[] frame, string scenario, long ticks)
    {
        string text = Encoding.UTF8.GetString(frame);
        const string dataPrefix = "data:";
        int dataIndex = text.IndexOf(dataPrefix, StringComparison.Ordinal);

        if (dataIndex < 0)
        {
            return frame;
        }

        int payloadStart = dataIndex + dataPrefix.Length;

        while (payloadStart < text.Length && text[payloadStart] == ' ')
        {
            payloadStart++;
        }

        int payloadEnd = text.IndexOf('\n', payloadStart);

        if (payloadEnd < 0)
        {
            payloadEnd = text.Length;
        }

        string payload = text[payloadStart..payloadEnd].TrimEnd('\r');

        if (payload.Length == 0 || payload.StartsWith('[') || payload[0] != '{')
        {
            return frame;
        }

        string[][] paths = scenario switch
        {
            "S2" or "S5" => ChatPaths,
            "S4" => MessagesPaths,
            "S6" or "S7" => ResponsesPaths,
            _ => [],
        };

        if (paths.Length == 0)
        {
            return frame;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            string[]? target = paths.FirstOrDefault(path => IsStringAt(document.RootElement, path));

            if (target is null)
            {
                return frame;
            }

            string marker = Marker(ticks);
            var buffer = new ArrayBufferWriter<byte>(frame.Length + marker.Length + 32);

            using (var writer = new Utf8JsonWriter(buffer))
            {
                Copy(document.RootElement, writer, [], target, marker);
            }

            string stamped = Encoding.UTF8.GetString(buffer.WrittenSpan);
            return Encoding.UTF8.GetBytes(text[..payloadStart] + stamped + text[payloadEnd..]);
        }
        catch (JsonException)
        {
            return frame;
        }
    }

    private static bool IsStringAt(JsonElement element, string[] path)
    {
        JsonElement current = element;

        foreach (string segment in path)
        {
            if (current.ValueKind == JsonValueKind.Object)
            {
                if (!current.TryGetProperty(segment, out current))
                {
                    return false;
                }
            }
            else if (current.ValueKind == JsonValueKind.Array
                     && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                     && index >= 0
                     && index < current.GetArrayLength())
            {
                current = current[index];
            }
            else
            {
                return false;
            }
        }

        return current.ValueKind == JsonValueKind.String;
    }

    private static bool SamePath(List<string> path, string[] target)
    {
        if (path.Count != target.Length)
        {
            return false;
        }

        for (int i = 0; i < path.Count; i++)
        {
            if (!string.Equals(path[i], target[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static void Copy(
        JsonElement element,
        Utf8JsonWriter writer,
        List<string> path,
        string[] target,
        string marker)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    path.Add(property.Name);
                    Copy(property.Value, writer, path, target, marker);
                    path.RemoveAt(path.Count - 1);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                int index = 0;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    path.Add(index.ToString(CultureInfo.InvariantCulture));
                    Copy(item, writer, path, target, marker);
                    path.RemoveAt(path.Count - 1);
                    index++;
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.String when SamePath(path, target):
                writer.WriteStringValue(element.GetString() + marker);
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}
