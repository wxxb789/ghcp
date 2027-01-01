using System.Buffers;
using System.Text.Json;
using System.Text.Unicode;

namespace Ghcp.Kernel.JsonRewrite;

internal sealed partial class JsonRewriteStream
{
    // The emptied-element predicates apply the earlier ops to decide, and the frame walk applies them
    // again to emit, so one marker token is stripped several times in a pass. Values are immutable for
    // the life of the stream, so the same source slice always strips to the same bytes. One reference
    // field, so a pass without a marker pays 8 bytes for it.
    private StrippedMarker? _lastStripped;

    private bool TryRewriteMarkerString(ReadOnlyMemory<byte> current, out ReadOnlyMemory<byte> replacement)
    {
        replacement = current;
        if (_lastStripped is { } last && current.Equals(last.Source))
        {
            replacement = last.Stripped;
            return true;
        }

        var reader = new Utf8JsonReader(current.Span, ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.String)
        {
            return false;
        }

        // Invalid UTF-8 never reaches here on the request path; the UTF-16 decode rejects it.
        if (!Utf8.IsValid(reader.ValueSpan))
        {
            return TryRewriteLoneSurrogateMarkerString(current, ref reader, ref replacement);
        }

        // Unescaping never grows a JSON string, in UTF-8 bytes as in UTF-16 code units.
        byte[] text = ArrayPool<byte>.Shared.Rent(reader.ValueSpan.Length);
        try
        {
            int length;
            try
            {
                length = reader.CopyString(text);
            }
            catch (InvalidOperationException) when (reader.ValueIsEscaped)
            {
                return TryRewriteLoneSurrogateMarkerString(current, ref reader, ref replacement);
            }

            if (!SubagentMarkerUtf8.TryLocateRemoval(text.AsMemory(0, length), out int beforeLength, out int afterStart))
            {
                return false;
            }

            // The removed range is longer than the joining newline, so the join fits in place.
            int kept = beforeLength;
            if (beforeLength > 0 && afterStart < length)
            {
                text[kept++] = (byte)'\n';
            }

            text.AsSpan(afterStart, length - afterStart).CopyTo(text.AsSpan(kept));
            kept += length - afterStart;

            using var buffer = new JsonRewriteBuffer(kept + 64);
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStringValue(text.AsSpan(0, kept));
            }

            replacement = buffer.WrittenMemory.ToArray();
            _lastStripped = new StrippedMarker(current, replacement);
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(text, clearArray: false);
        }
    }

    // A lone surrogate has no UTF-8 form, so this text keeps its UTF-16 code units.
    private bool TryRewriteLoneSurrogateMarkerString(
        ReadOnlyMemory<byte> current,
        ref Utf8JsonReader reader,
        ref ReadOnlyMemory<byte> replacement)
    {
        string text = JsonWireString.Decode(ref reader);
        string stripped = SubagentMarkerText.Strip(text, out _);
        if (string.Equals(stripped, text, StringComparison.Ordinal))
        {
            return false;
        }

        replacement = JsonWireString.Encode(stripped);
        _lastStripped = new StrippedMarker(current, replacement);
        return true;
    }

    private sealed record StrippedMarker(ReadOnlyMemory<byte> Source, ReadOnlyMemory<byte> Stripped);
}
