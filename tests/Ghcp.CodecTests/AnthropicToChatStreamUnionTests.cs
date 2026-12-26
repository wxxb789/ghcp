using System.Buffers;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Sse;

namespace Ghcp.CodecTests;

public sealed class AnthropicToChatStreamUnionTests
{
    [Test, Timeout(10_000)]
    public async Task EventUnionExhaustivelyEncodesOrThrows(CancellationToken ct)
    {
        ConversationText text = ConversationText.FromOwned("example");
        var cases = new (string Name, ConversationStreamEvent Event, string[]? ExpectedTypes)[]
        {
            (nameof(ConversationStreamEvent.ResponseStartedEvent), new ConversationStreamEvent.ResponseStartedEvent(text, text), ["message_start"]),
            (nameof(ConversationStreamEvent.PartStartedEvent), new ConversationStreamEvent.PartStartedEvent(2, ConversationStreamPartKind.Text),
                ["content_block_start"]),
            (nameof(ConversationStreamEvent.TextDeltaEvent), new ConversationStreamEvent.TextDeltaEvent(2, text), ["content_block_delta"]),
            (nameof(ConversationStreamEvent.ReasoningDeltaEvent), new ConversationStreamEvent.ReasoningDeltaEvent(2, text), ["content_block_delta"]),
            (nameof(ConversationStreamEvent.ToolArgumentsDeltaEvent), new ConversationStreamEvent.ToolArgumentsDeltaEvent(2, text), ["content_block_delta"]),
            (nameof(ConversationStreamEvent.SignatureDeltaEvent), new ConversationStreamEvent.SignatureDeltaEvent(2, text), ["content_block_delta"]),
            (nameof(ConversationStreamEvent.CitationAddedEvent), new ConversationStreamEvent.CitationAddedEvent(2, default), null),
            (nameof(ConversationStreamEvent.PartCompletedEvent), new ConversationStreamEvent.PartCompletedEvent(2), ["content_block_stop"]),
            (nameof(ConversationStreamEvent.UsageUpdatedEvent), new ConversationStreamEvent.UsageUpdatedEvent(new ConversationTokenUsage(OutputTokens: 7)), []),
            (nameof(ConversationStreamEvent.ResponseCompletedEvent), new ConversationStreamEvent.ResponseCompletedEvent(ConversationStopReason.EndTurn),
                ["message_delta", "message_stop"]),
            (nameof(ConversationStreamEvent.StreamFailedEvent), new ConversationStreamEvent.StreamFailedEvent(ProxyError.Internal("test")), ["error"]),
            (nameof(ConversationStreamEvent.KeepAliveEvent), new ConversationStreamEvent.KeepAliveEvent(), ["ping"]),
            (nameof(ConversationStreamEvent.RefusalDeltaEvent), new ConversationStreamEvent.RefusalDeltaEvent(2, text), null),
            (nameof(ConversationStreamEvent.PhaseChangedEvent), new ConversationStreamEvent.PhaseChangedEvent(text), null),
        };

        await AnthropicToChatUnionFixture.AssertCoverageAsync(nameof(ConversationStreamEvent), cases.Select(item => item.Name));
        await Assert.That(cases.Select(item => item.Event.Kind).Append(default).Order().SequenceEqual(Enum.GetValues<ConversationStreamEventKind>()))
            .IsTrue();
        foreach ((string name, ConversationStreamEvent item, string[]? expectedTypes) in cases)
        {
            var output = new ArrayBufferWriter<byte>();
            using var encoder = new AnthropicMessagesStreamEncoder(output);
            if (expectedTypes is null)
            {
                await Assert.That(() => encoder.Write(item)).Throws<NotSupportedException>().Because(name);
                continue;
            }

            encoder.Write(item);
            await Assert.That(EventTypes(output.WrittenMemory).SequenceEqual(expectedTypes)).IsTrue().Because(name);
            if (expectedTypes.Length == 0)
            {
                await Assert.That(output.WrittenCount).IsEqualTo(0).Because(name);
            }

            if (item.Kind == ConversationStreamEventKind.UsageUpdated)
            {
                encoder.Write(new ConversationStreamEvent.ResponseCompletedEvent(ConversationStopReason.EndTurn));
                using var frameReader = new SseFrameReader();
                var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(output.WrittenMemory));
                _ = frameReader.TryRead(ref reader, out SseFrame frame, isFinalBlock: true);
                using JsonDocument body = JsonDocument.Parse(frame.Data);
                await Assert.That(body.RootElement.GetProperty("usage").GetProperty("output_tokens").GetInt32()).IsEqualTo(7);
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task EveryPartStartKindHasAnExplicitProjection(CancellationToken ct)
    {
        ConversationText id = ConversationText.FromOwned("call-1");
        ConversationText name = ConversationText.FromOwned("lookup");
        foreach (ConversationStreamPartKind kind in Enum.GetValues<ConversationStreamPartKind>())
        {
            if (kind == ConversationStreamPartKind.Refusal)
            {
                var refusedOutput = new ArrayBufferWriter<byte>();
                using var refusedEncoder = new AnthropicMessagesStreamEncoder(refusedOutput);
                await Assert.That(() => refusedEncoder.Write(new ConversationStreamEvent.PartStartedEvent(2, kind, id, name)))
                    .Throws<NotSupportedException>();
                continue;
            }

            string expected = kind switch
            {
                ConversationStreamPartKind.Text => "text",
                ConversationStreamPartKind.Reasoning => "thinking",
                ConversationStreamPartKind.ToolCall => "tool_use",
                _ => throw new InvalidDataException($"No Anthropic expectation for stream part {kind}."),
            };
            var output = new ArrayBufferWriter<byte>();
            using var encoder = new AnthropicMessagesStreamEncoder(output);
            encoder.Write(new ConversationStreamEvent.PartStartedEvent(2, kind, id, name));

            using var frames = new SseFrameReader();
            var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(output.WrittenMemory));
            if (!frames.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
            {
                throw new InvalidDataException($"No part start frame for {kind}.");
            }

            string? eventName = frame.Event;
            using JsonDocument body = JsonDocument.Parse(frame.Data);
            await Assert.That(eventName).IsEqualTo("content_block_start");
            JsonElement part = body.RootElement.GetProperty("content_block");
            await Assert.That(part.GetProperty("type").GetString()).IsEqualTo(expected);
            if (kind == ConversationStreamPartKind.ToolCall)
            {
                await Assert.That(part.GetProperty("id").GetString()).IsEqualTo("call-1");
                await Assert.That(part.GetProperty("name").GetString()).IsEqualTo("lookup");
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task UnknownEventAndPartKindThrow(CancellationToken ct)
    {
        using var encoder = new AnthropicMessagesStreamEncoder(new ArrayBufferWriter<byte>());
        await Assert.That(() => encoder.Write(default)).Throws<NotSupportedException>();
        await Assert.That(() => encoder.Write(new ConversationStreamEvent.PartStartedEvent(0, (ConversationStreamPartKind)(-1))))
            .Throws<NotSupportedException>();
        foreach (ConversationStopReason reason in Enum.GetValues<ConversationStopReason>().Append((ConversationStopReason)(-1)))
        {
            if (!AnthropicToChatUnionFixture.EncodesStopReason(reason))
            {
                await Assert.That(() => encoder.Write(new ConversationStreamEvent.ResponseCompletedEvent(reason)))
                    .Throws<NotSupportedException>().Because(reason.ToString());
            }
        }
    }

    private static List<string?> EventTypes(ReadOnlyMemory<byte> bytes)
    {
        using var frames = new SseFrameReader();
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(bytes));
        var events = new List<string?>();
        while (frames.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
        {
            events.Add(frame.Event);
        }

        return events;
    }
}
