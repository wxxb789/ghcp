using System.Buffers;
using System.Text.Json;
using System.Text.Unicode;

namespace Ghcp.Features.CopilotChatWire;

/// <summary>Projects one Chat chunk per call. Rewritten storage is valid until the next call.</summary>
public sealed class CopilotChatStreamProjection : IDisposable
{
    private static readonly string[] ChoiceKeys = ["index", "finish_reason", "logprobs", "delta"];
    private static readonly string[] DeltaKeys = ["role", "content", "reasoning_text", "tool_calls"];
    private readonly ArrayBufferWriter<byte> _output = new(256);
    private readonly Utf8JsonWriter _writer;

    public CopilotChatStreamProjection() => _writer = new Utf8JsonWriter(_output);

    public bool TryProject(ReadOnlyMemory<byte> input, out ReadOnlyMemory<byte> projected)
    {
        projected = default;
        ReadOnlySpan<byte> bytes = input.Span;
        bool bom = bytes.StartsWith("\uFEFF"u8);
        if (bom)
        {
            bytes = bytes[3..];
        }

        if (!Utf8.IsValid(bytes))
        {
            return false;
        }

        _output.Clear();
        if (bom)
        {
            _output.Write("\uFEFF"u8);
        }

        _writer.Reset(_output);
        bool multiline = bytes.IndexOfAny((byte)'\r', (byte)'\n') >= 0;
        bool changed = multiline;
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = 1024 });
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject
                || !WriteObject(ref reader, bytes, CopilotChatFrameProjection.RootKeys, "choices", multiline, ref changed)
                || reader.Read())
            {
                return false;
            }

            _writer.Flush();
            projected = changed ? _output.WrittenMemory : input;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private bool WriteObject(
        ref Utf8JsonReader reader,
        ReadOnlySpan<byte> input,
        string[] allowedKeys,
        string? requiredKey,
        bool multiline,
        ref bool changed)
    {
        bool sawRequired = false;
        bool sawRole = false;
        _writer.WriteStartObject();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            string? key = FindKey(ref reader, allowedKeys);
            reader.Read();
            if (key is null)
            {
                reader.Skip();
                changed = true;
                continue;
            }

            if (key == "role" && !sawRole)
            {
                sawRole = true;
                if (DropRole(ref reader))
                {
                    changed = true;
                    continue;
                }
            }

            _writer.WritePropertyName(key);
            if (key == requiredKey && !sawRequired)
            {
                sawRequired = true;
                if (key == "choices")
                {
                    if (!WriteChoices(ref reader, input, multiline, ref changed))
                    {
                        return false;
                    }
                }
                else if (reader.TokenType == JsonTokenType.Null)
                {
                    return false;
                }
                else if (reader.TokenType == JsonTokenType.StartObject)
                {
                    if (!WriteObject(ref reader, input, DeltaKeys, null, multiline, ref changed))
                    {
                        return false;
                    }
                }
                else
                {
                    reader.Skip();
                    _writer.WriteRawValue("{}"u8, skipInputValidation: true);
                    changed = true;
                }
            }
            else
            {
                int start = (int)reader.TokenStartIndex;
                reader.Skip();
                WriteRaw(input[start..(int)reader.BytesConsumed], multiline);
            }
        }

        if (reader.TokenType != JsonTokenType.EndObject || (requiredKey is not null && !sawRequired))
        {
            return false;
        }

        _writer.WriteEndObject();
        return true;
    }

    private bool WriteChoices(ref Utf8JsonReader reader, ReadOnlySpan<byte> input, bool multiline, ref bool changed)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            return false;
        }

        _writer.WriteStartArray();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.StartObject
                || !WriteObject(ref reader, input, ChoiceKeys, "delta", multiline, ref changed))
            {
                return false;
            }
        }

        if (reader.TokenType != JsonTokenType.EndArray)
        {
            return false;
        }

        _writer.WriteEndArray();
        return true;
    }

    private static string? FindKey(ref Utf8JsonReader reader, string[] allowedKeys)
    {
        foreach (string key in allowedKeys)
        {
            if (reader.ValueTextEquals(key))
            {
                return key;
            }
        }

        return null;
    }

    private static bool DropRole(ref Utf8JsonReader reader) => reader.TokenType switch
    {
        JsonTokenType.Null or JsonTokenType.False => true,
        JsonTokenType.Number => reader.TryGetDouble(out double number) && number == 0,
        JsonTokenType.String => reader.ValueSpan.IsEmpty || reader.ValueTextEquals("developer"u8),
        _ => false,
    };

    private void WriteRaw(ReadOnlySpan<byte> raw, bool multiline)
    {
        if (!multiline || raw.IndexOfAny((byte)'\r', (byte)'\n') < 0)
        {
            _writer.WriteRawValue(raw, skipInputValidation: true);
            return;
        }

        // Literal CR and LF can only be whitespace in a validated JSON token or subtree.
        byte[]? rented = null;
        Span<byte> line = raw.Length <= 512 ? stackalloc byte[raw.Length] : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));
        try
        {
            int length = 0;
            foreach (byte value in raw)
            {
                if (value is not ((byte)'\r' or (byte)'\n'))
                {
                    line[length++] = value;
                }
            }

            _writer.WriteRawValue(line[..length], skipInputValidation: true);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }
    }

    public void Dispose() => _writer.Dispose();
}
