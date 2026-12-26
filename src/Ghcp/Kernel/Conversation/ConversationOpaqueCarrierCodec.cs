namespace Ghcp.Kernel.Conversation;

/// <summary>
/// The Messages `signature` encoding of a Responses reasoning or compaction item
/// (ghc-proxy `signature-codec.ts`): reasoning is `&lt;encrypted&gt;@&lt;id&gt;` split at the
/// last separator, compaction is `cm1#&lt;encrypted&gt;@&lt;id&gt;` split at the first, and a
/// redacted block's `data` is the whole payload with no id.
/// </summary>
public static class ConversationOpaqueCarrierCodec
{
    private const string CompactionPrefix = "cm1#";
    private const char Separator = '@';

    /// <summary>The Messages `signature` text for a reasoning part's carrier.</summary>
    public static ConversationText Encode(ConversationPart.ReasoningPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (part.Carrier is not { } carrier)
        {
            return default;
        }

        string encrypted = carrier.EncryptedContent?.Decode() ?? string.Empty;
        string id = carrier.ItemId?.Decode() ?? string.Empty;
        return carrier.Kind switch
        {
            ConversationCarrierKind.Reasoning => ConversationText.FromOwned($"{encrypted}@{id}"),
            ConversationCarrierKind.Compaction => ConversationText.FromOwned(
                $"{CompactionPrefix}{encrypted}@{id}"),
            ConversationCarrierKind.Redacted => carrier.Signature,
            _ => throw new ArgumentOutOfRangeException(nameof(part), carrier.Kind, "Unexpected carrier kind."),
        };
    }

    /// <summary>
    /// Decode a Messages `signature` into its carrier. A signature with no usable separator
    /// yields a carrier with an empty id, which never replays.
    /// </summary>
    public static ConversationOpaqueCarrier Decode(ConversationText signature)
    {
        string text = signature.Decode();
        if (text.StartsWith(CompactionPrefix, StringComparison.Ordinal))
        {
            string raw = text[CompactionPrefix.Length..];
            int split = raw.IndexOf(Separator, StringComparison.Ordinal);
            if (split <= 0 || split == raw.Length - 1)
            {
                return new ConversationOpaqueCarrier(signature, ConversationCarrierKind.Compaction);
            }

            return new ConversationOpaqueCarrier(
                signature,
                ConversationCarrierKind.Compaction,
                ConversationText.FromOwned(raw[..split]),
                ConversationText.FromOwned(raw[(split + 1)..]));
        }

        int reasoningSplit = text.LastIndexOf(Separator);
        if (reasoningSplit <= 0 || reasoningSplit == text.Length - 1)
        {
            return new ConversationOpaqueCarrier(
                signature,
                ConversationCarrierKind.Reasoning,
                ConversationText.FromOwned(text));
        }

        return new ConversationOpaqueCarrier(
            signature,
            ConversationCarrierKind.Reasoning,
            ConversationText.FromOwned(text[..reasoningSplit]),
            ConversationText.FromOwned(text[(reasoningSplit + 1)..]));
    }
}
