using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// The translated Requests body's `instructions` value: the system blocks the Messages client sent,
/// joined with one space the way ghc-proxy joins them, then escaped like every other JS string.
/// </summary>
public static partial class CopilotResponsesRequestEncoder
{
    private static void WriteInstructions(Utf8JsonWriter writer, ConversationRequest request)
    {
        writer.WritePropertyName("instructions");
        if (TryWriteRawInstructions(writer, request.Instructions))
        {
            return;
        }

        string? instructions = JoinInstructions(request);
        if (instructions is null)
        {
            writer.WriteNullValue();
            return;
        }

        JsJsonWriter.WriteString(writer, instructions);
    }

    /// <summary>
    /// Writes the joined instructions straight from the source tokens when every block is an
    /// escape-free UTF-8 string. The join is then a byte-for-byte copy of the parts plus one space
    /// between them, where <see cref="JoinInstructions"/> would transcode the whole system prompt to
    /// UTF-16, build it twice in a <see cref="System.Text.StringBuilder"/> and escape it back (the
    /// largest allocation the S6 encode had). A part with escapes or invalid UTF-8 keeps the
    /// transcoding path, and so does synthesized (owned) text.
    /// </summary>
    private static bool TryWriteRawInstructions(Utf8JsonWriter writer, ReadOnlySpan<ConversationPart> instructions)
    {
        if (instructions.Length == 0)
        {
            return false;
        }

        int content = 0;
        int separators = 0;
        foreach (ConversationPart part in instructions)
        {
            if (part is not ConversationPart.TextPart block)
            {
                continue;
            }

            if (!block.Text.TryGetRawContent(out ReadOnlySpan<byte> raw))
            {
                return false;
            }

            // The joined form puts a space before every block except the leading empty ones.
            if (content > 0)
            {
                separators++;
            }

            content += raw.Length;
        }

        if (content == 0)
        {
            // Every block decoded to empty text, which the joined form writes as null.
            writer.WriteNullValue();
            return true;
        }

        using var joined = new JsonRewriteBuffer(content + separators + 2);
        AppendByte(joined, (byte)'"');
        int written = 0;
        foreach (ConversationPart part in instructions)
        {
            if (part is not ConversationPart.TextPart block
                || !block.Text.TryGetRawContent(out ReadOnlySpan<byte> raw))
            {
                // The counting pass above already rejected this part; nothing has reached the writer.
                return false;
            }

            if (written > 0)
            {
                AppendByte(joined, (byte)' ');
            }

            Span<byte> destination = joined.GetSpan(raw.Length);
            raw.CopyTo(destination);
            joined.Advance(raw.Length);
            written += raw.Length;
        }

        AppendByte(joined, (byte)'"');
        writer.WriteRawValue(joined.WrittenMemory.Span, skipInputValidation: true);
        return true;
    }

    private static void AppendByte(JsonRewriteBuffer output, byte value)
    {
        Span<byte> destination = output.GetSpan(1);
        destination[0] = value;
        output.Advance(1);
    }

    private static string? JoinInstructions(ConversationRequest request)
    {
        if (request.Instructions.Length == 0)
        {
            return null;
        }

        var text = new System.Text.StringBuilder();
        foreach (ConversationPart part in request.Instructions)
        {
            if (part is not ConversationPart.TextPart block)
            {
                continue;
            }

            if (text.Length > 0)
            {
                text.Append(' ');
            }

            text.Append(block.Text.Decode());
        }

        return text.Length > 0 ? text.ToString() : null;
    }
}
