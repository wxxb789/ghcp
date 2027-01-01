using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ghcp.Kernel.Sse;

namespace Ghcp.CodecTests;

/// <summary>
/// Builds the grown variant of a scenario fixture: every text payload becomes four times longer and
/// carries <c>\n</c>, <c>\"</c> and non-ASCII text. Only those string tokens are re-spelled; every other
/// byte of the fixture is copied. Base64 <c>data</c> grows without escapes.
/// </summary>
internal static class TranscodingPayloads
{
    private const int Growth = 4;
    private const string Filler = "\nline \"quoted\" café 中文 words ";

    // Safe inside a JSON string that is itself carried in a JSON string (tool arguments).
    private const string ArgumentFiller = "x\\ny \\\"z\\\" é ";

    private static readonly SearchValues<char> Structural = SearchValues.Create("{}[]:,\"");

    private static readonly HashSet<string> TextKeys = new(StringComparer.Ordinal)
    {
        "arguments", "content", "data", "delta", "description", "instructions", "output",
        "reasoning_text", "system", "text", "thinking",
    };

    public static byte[] GrowJson(ReadOnlySpan<byte> json)
    {
        var output = new ArrayBufferWriter<byte>(json.Length * Growth);
        var reader = new Utf8JsonReader(json);
        string? key = null;
        string? eventType = null;
        int copied = 0;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName)
            {
                key = reader.GetString();
                continue;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
                string value = reader.GetString()!;
                if (key == "type")
                {
                    eventType ??= value;
                }
                else if (key is not null && TextKeys.Contains(key) && value.Length > 0)
                {
                    bool arguments = key == "arguments"
                        || (key == "delta" && eventType == "response.function_call_arguments.delta");
                    string grown = key == "data" ? Repeat(value) : arguments ? GrowArguments(value) : Grow(value);
                    output.Write(json[copied..(int)reader.TokenStartIndex]);
                    output.Write("\""u8);
                    output.Write(JsonEncodedText.Encode(grown, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).EncodedUtf8Bytes);
                    output.Write("\""u8);
                    copied = (int)reader.BytesConsumed;
                }
            }

            key = null;
        }

        output.Write(json[copied..]);
        return output.WrittenSpan.ToArray();
    }

    public static byte[] GrowSse(byte[] payload)
    {
        var output = new ArrayBufferWriter<byte>(payload.Length * Growth);
        var input = new SequenceReader<byte>(new ReadOnlySequence<byte>(payload));
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        while (frames.TryRead(ref input, out SseFrame frame, isFinalBlock: true))
        {
            if (frame.Event is { } name)
            {
                output.Write(Encoding.UTF8.GetBytes($"event: {name}\n"));
            }

            output.Write("data: "u8);
            output.Write(frame.Data.Span.SequenceEqual("[DONE]"u8) ? frame.Data.Span : GrowJson(frame.Data.Span));
            output.Write("\n\n"u8);
        }

        return output.WrittenSpan.ToArray();
    }

    private static string Grow(string value)
    {
        var grown = new StringBuilder(value);
        while (grown.Length < value.Length * Growth)
        {
            grown.Append(Filler);
        }

        return grown.ToString();
    }

    // Arguments are JSON, possibly split across frames: grow only inside a string value.
    private static string GrowArguments(string value)
    {
        var filler = new StringBuilder();
        while (filler.Length < value.Length * (Growth - 1))
        {
            filler.Append(ArgumentFiller);
        }

        if (value.EndsWith("\"}", StringComparison.Ordinal))
        {
            return value.Insert(value.Length - 2, filler.ToString());
        }

        return value.AsSpan().IndexOfAny(Structural) < 0 ? value + filler : value;
    }

    private static string Repeat(string value) => string.Concat(Enumerable.Repeat(value, Growth));
}
