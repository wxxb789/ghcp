using System.Buffers;
using System.Text.Json;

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

        // A JSON string never decodes to more UTF-16 code units than it has bytes.
        char[] text = ArrayPool<char>.Shared.Rent(reader.ValueSpan.Length);
        try
        {
            int length = JsonWireString.Decode(ref reader, text);
            if (!SubagentMarkerText.TryLocateRemoval(text.AsMemory(0, length), out _, out int beforeLength, out int afterStart))
            {
                return false;
            }

            // The removed range is longer than the joining newline, so the join fits in place.
            int kept = beforeLength;
            if (beforeLength > 0 && afterStart < length)
            {
                text[kept++] = '\n';
            }

            text.AsSpan(afterStart, length - afterStart).CopyTo(text.AsSpan(kept));
            kept += length - afterStart;

            using var buffer = new JsonRewriteBuffer(kept + 64);
            JsonWireString.Encode(text.AsSpan(0, kept), buffer);
            replacement = buffer.WrittenMemory.ToArray();
            _lastStripped = new StrippedMarker(current, replacement);
            return true;
        }
        finally
        {
            ArrayPool<char>.Shared.Return(text, clearArray: false);
        }
    }

    private sealed record StrippedMarker(ReadOnlyMemory<byte> Source, ReadOnlyMemory<byte> Stripped);
}
