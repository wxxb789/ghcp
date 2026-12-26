using Ghcp.Kernel.Conversation;

namespace Ghcp.CodecTests;

/// <summary>
/// The Messages `signature` codec of a Responses reasoning or compaction carrier
/// (ghc-proxy `signature-codec.ts`): both directions byte-equal, both split rules, and
/// the replay guard that keeps an id-less carrier off the wire.
/// </summary>
public sealed class ResponsesCarrierTests
{
    [Test, Timeout(10_000)]
    public async Task ReasoningCarrierRoundTripsEncryptedContentAndId(CancellationToken ct)
    {
        ConversationOpaqueCarrier carrier = ConversationOpaqueCarrierCodec.Decode(Owning("cipher@rs_123"));
        await Assert.That(carrier.Kind).IsEqualTo(ConversationCarrierKind.Reasoning);
        await Assert.That(carrier.EncryptedContent?.Decode()).IsEqualTo("cipher");
        await Assert.That(carrier.ItemId?.Decode()).IsEqualTo("rs_123");
        await Assert.That(ConversationOpaqueCarrierCodec.Encode(new ConversationPart.ReasoningPart { Carrier = carrier }).Decode())
            .IsEqualTo("cipher@rs_123");
    }

    [Test, Timeout(10_000)]
    public async Task CompactionCarrierRoundTripsEncryptedContentAndId(CancellationToken ct)
    {
        ConversationOpaqueCarrier carrier = ConversationOpaqueCarrierCodec.Decode(Owning("cm1#cipher@cmp_1"));
        await Assert.That(carrier.Kind).IsEqualTo(ConversationCarrierKind.Compaction);
        await Assert.That(carrier.EncryptedContent?.Decode()).IsEqualTo("cipher");
        await Assert.That(carrier.ItemId?.Decode()).IsEqualTo("cmp_1");
        await Assert.That(ConversationOpaqueCarrierCodec.Encode(new ConversationPart.ReasoningPart { Carrier = carrier }).Decode())
            .IsEqualTo("cm1#cipher@cmp_1");
    }

    [Test, Timeout(10_000)]
    public async Task ReasoningSplitsAtTheLastSeparator(CancellationToken ct)
    {
        ConversationOpaqueCarrier carrier = ConversationOpaqueCarrierCodec.Decode(Owning("a@b@c"));
        await Assert.That(carrier.EncryptedContent?.Decode()).IsEqualTo("a@b");
        await Assert.That(carrier.ItemId?.Decode()).IsEqualTo("c");
    }

    [Test, Timeout(10_000)]
    public async Task CompactionSplitsAtTheFirstSeparator(CancellationToken ct)
    {
        ConversationOpaqueCarrier carrier = ConversationOpaqueCarrierCodec.Decode(Owning("cm1#a@b@c"));
        await Assert.That(carrier.EncryptedContent?.Decode()).IsEqualTo("a");
        await Assert.That(carrier.ItemId?.Decode()).IsEqualTo("b@c");
    }

    [Test, Timeout(10_000)]
    public async Task SignatureWithoutASeparatorHasNoIdAndNeverReplays(CancellationToken ct)
    {
        ConversationOpaqueCarrier carrier = ConversationOpaqueCarrierCodec.Decode(Owning("opaque"));
        await Assert.That(carrier.Kind).IsEqualTo(ConversationCarrierKind.Reasoning);
        await Assert.That(carrier.EncryptedContent?.Decode()).IsEqualTo("opaque");
        await Assert.That(carrier.ItemId is null || carrier.ItemId.Value.Decode().Length == 0).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task EmptySideNeverReplays(CancellationToken ct)
    {
        ConversationOpaqueCarrier leading = ConversationOpaqueCarrierCodec.Decode(Owning("@only-id-lost"));
        ConversationOpaqueCarrier trailing = ConversationOpaqueCarrierCodec.Decode(Owning("only-encrypted@"));
        await Assert.That(leading.ItemId is null || leading.ItemId.Value.Decode().Length == 0).IsTrue();
        await Assert.That(trailing.ItemId is null || trailing.ItemId.Value.Decode().Length == 0).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task CompactionMissingASideNeverReplays(CancellationToken ct)
    {
        ConversationOpaqueCarrier emptyEncrypted = ConversationOpaqueCarrierCodec.Decode(Owning("cm1#@cmp_1"));
        ConversationOpaqueCarrier emptyId = ConversationOpaqueCarrierCodec.Decode(Owning("cm1#cipher@"));
        await Assert.That(emptyEncrypted.Kind).IsEqualTo(ConversationCarrierKind.Compaction);
        await Assert.That(emptyId.Kind).IsEqualTo(ConversationCarrierKind.Compaction);
        await Assert.That(emptyEncrypted.EncryptedContent is null).IsTrue();
        await Assert.That(emptyId.ItemId is null).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task RedactedCarrierReplaysWithoutAnId(CancellationToken ct)
    {
        var carrier = new ConversationOpaqueCarrier(
            Owning("redacted-data"),
            ConversationCarrierKind.Redacted,
            EncryptedContent: Owning("redacted-data"));
        await Assert.That(ConversationOpaqueCarrierCodec.Encode(new ConversationPart.ReasoningPart { Carrier = carrier }).Decode())
            .IsEqualTo("redacted-data");
    }

    [Test, Timeout(10_000)]
    public async Task EncryptedContentCarryingThePrefixStaysReasoning(CancellationToken ct)
    {
        ConversationOpaqueCarrier carrier = ConversationOpaqueCarrierCodec.Decode(Owning("cm1#inside@rs_9"));
        await Assert.That(carrier.Kind).IsEqualTo(ConversationCarrierKind.Compaction);
        await Assert.That(carrier.EncryptedContent?.Decode()).IsEqualTo("inside");
        await Assert.That(carrier.ItemId?.Decode()).IsEqualTo("rs_9");

        ConversationOpaqueCarrier nested = ConversationOpaqueCarrierCodec.Decode(Owning("a@cm1#b@rs_4"));
        await Assert.That(nested.Kind).IsEqualTo(ConversationCarrierKind.Reasoning);
        await Assert.That(nested.EncryptedContent?.Decode()).IsEqualTo("a@cm1#b");
        await Assert.That(nested.ItemId?.Decode()).IsEqualTo("rs_4");
    }

    private static ConversationText Owning(string value) => ConversationText.FromOwned(value);
}
