using System.Buffers;
using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

internal sealed partial class JsonRewriteStream
{
    /// <summary>
    /// <see cref="JsonRewriteMessagesPredicates.IsPlaceholderThinking"/> on the token stream: the last
    /// spelling of a property wins, and no name or value becomes a string. A lone surrogate, which the
    /// reader cannot unescape, takes the DOM predicate.
    /// </summary>
    private static bool EvaluatePlaceholderThinking(ReadOnlyMemory<byte> value)
    {
        try
        {
            var reader = new Utf8JsonReader(value.Span, ReaderOptions);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }

            bool isThinking = false;
            bool hasThinking = false;
            bool hasSignature = false;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                bool type = reader.ValueTextEquals("type"u8);
                bool thinking = reader.ValueTextEquals("thinking"u8);
                bool signature = reader.ValueTextEquals("signature"u8);
                reader.Read();
                bool text = reader.TokenType == JsonTokenType.String;
                if (type)
                {
                    isThinking = text && reader.ValueTextEquals("thinking"u8);
                }
                else if (thinking)
                {
                    hasThinking = text && !reader.ValueSpan.IsEmpty && !reader.ValueTextEquals("Thinking..."u8);
                }
                else if (signature)
                {
                    hasSignature = text && IsUsableSignature(ref reader);
                }

                reader.Skip();
            }

            return isThinking && !(hasThinking && hasSignature);
        }
        catch (InvalidOperationException)
        {
            return EvaluatePlaceholderThinkingDom(value);
        }
    }

    // Non-empty, no '@', and not a compaction carrier ("cm1#").
    private static bool IsUsableSignature(ref Utf8JsonReader reader)
    {
        if (!reader.ValueIsEscaped)
        {
            return IsUsableSignature(reader.ValueSpan);
        }

        byte[] text = ArrayPool<byte>.Shared.Rent(reader.ValueSpan.Length);
        try
        {
            return IsUsableSignature(text.AsSpan(0, reader.CopyString(text)));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(text, clearArray: false);
        }
    }

    private static bool IsUsableSignature(ReadOnlySpan<byte> signature) =>
        !signature.IsEmpty && !signature.Contains((byte)'@') && !signature.StartsWith("cm1#"u8);
}
