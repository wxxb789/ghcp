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
    /// Writes the joined instructions straight from the source tokens when every block's token is
    /// already the ECMAScript spelling of its text (raw bytes plus the escapes the JS escaper
    /// produces, i.e. what a real multi-line prompt carries). The join is then a byte-for-byte copy
    /// of the parts plus one space between them, where <see cref="JoinInstructions"/> would transcode
    /// the whole system prompt to UTF-16, build it twice in a <see cref="System.Text.StringBuilder"/>
    /// and escape it back (the largest allocation the S6 encode had). A part with an alternate escape
    /// spelling, invalid UTF-8 or synthesized (owned) text keeps the transcoding path.
    /// </summary>
    private static bool TryWriteRawInstructions(Utf8JsonWriter writer, ReadOnlySpan<ConversationPart> instructions)
    {
        if (instructions.Length == 0)
        {
            return false;
        }

        // The joined token is at most the quoted tokens' content plus one separator per block.
        int capacity = 2;
        foreach (ConversationPart part in instructions)
        {
            if (part is ConversationPart.TextPart block)
            {
                capacity += Math.Max(0, block.Text.TokenLength - 2) + 1;
            }
        }

        using var joined = new JsonRewriteBuffer(capacity);
        AppendByte(joined, (byte)'"');
        int written = 0;
        foreach (ConversationPart part in instructions)
        {
            if (part is not ConversationPart.TextPart block)
            {
                continue;
            }

            if (!block.Text.TryGetJsEscapedContent(out ReadOnlySpan<byte> content))
            {
                // Nothing has reached the writer: the buffer is discarded and the caller transcodes.
                return false;
            }

            // The joined form puts a space before every block except the leading empty ones.
            if (content.IsEmpty)
            {
                continue;
            }

            if (written > 0)
            {
                AppendByte(joined, (byte)' ');
            }

            content.CopyTo(joined.GetSpan(content.Length));
            joined.Advance(content.Length);
            written += content.Length;
        }

        if (written == 0)
        {
            // Every block decoded to empty text, which the joined form writes as null.
            writer.WriteNullValue();
            return true;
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
