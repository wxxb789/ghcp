using System.Buffers;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Kernel.Conversation;

namespace Ghcp.CodecTests;

public sealed class AnthropicToChatResponseUnionTests
{
    [Test, Timeout(10_000)]
    public async Task PartUnionExhaustivelyEncodesOrThrows(CancellationToken ct)
    {
        ConversationText text = ConversationText.FromOwned("example");
        ConversationText mediaType = ConversationText.FromOwned("image/png");
        var cases = new (string Name, ConversationPart Input, string? Expected)[]
        {
            (nameof(ConversationPart.TextPart), new ConversationPart.TextPart(text), """{"type":"text","text":"example"}"""),
            (nameof(ConversationPart.ImagePart), new ConversationPart.ImagePart(null, text, mediaType),
                """{"type":"text","text":"[unsupported image content omitted: image/png]"}"""),
            (nameof(ConversationPart.DocumentPart), new ConversationPart.DocumentPart(text), null),
            (nameof(ConversationPart.SearchResultPart), new ConversationPart.SearchResultPart(text, text, [text]), null),
            (nameof(ConversationPart.ToolCallPart), new ConversationPart.ToolCallPart(text, text, ConversationJson.FromOwned("{}"u8.ToArray())),
                """{"type":"tool_use","id":"example","name":"example","input":{}}"""),
            (nameof(ConversationPart.ToolResultPart), new ConversationPart.ToolResultPart(text, []),
                """{"type":"text","text":"[unsupported tool_result omitted: example]"}"""),
            (nameof(ConversationPart.ReasoningPart), new ConversationPart.ReasoningPart(text),
                """{"type":"thinking","thinking":"example"}"""),
            (nameof(ConversationPart.ToolAdditionPart), new ConversationPart.ToolAdditionPart(text), null),
            (nameof(ConversationPart.ToolRemovalPart), new ConversationPart.ToolRemovalPart(text), null),
            (nameof(ConversationPart.ToolReferencePart), new ConversationPart.ToolReferencePart(text), null),
            (nameof(ConversationPart.RefusalPart), new ConversationPart.RefusalPart(text), null),
        };

        await AnthropicToChatUnionFixture.AssertCoverageAsync(nameof(ConversationPart), cases.Select(item => item.Name));
        foreach ((string name, ConversationPart input, string? expected) in cases)
        {
            var output = new ArrayBufferWriter<byte>();
            var response = new ConversationResponse(text, text, [input], ConversationStopReason.EndTurn, default);
            if (expected is null)
            {
                await Assert.That(() => AnthropicMessagesResponseEncoder.Write(output, response))
                    .Throws<NotSupportedException>().Because(name);
                continue;
            }

            AnthropicMessagesResponseEncoder.Write(output, response);
            using JsonDocument document = JsonDocument.Parse(output.WrittenMemory);
            using JsonDocument expectedDocument = JsonDocument.Parse(expected);
            await Assert.That(FixtureJson.CanonicalEqual(document.RootElement.GetProperty("content")[0], expectedDocument.RootElement))
                .IsTrue().Because(name);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ImageWithoutAMediaTypeCannotBeEncoded(CancellationToken ct)
    {
        ConversationText text = ConversationText.FromOwned("https://example.invalid/image.png");
        var response = new ConversationResponse(text, text, [new ConversationPart.ImagePart(text, null, null)], ConversationStopReason.EndTurn, default);
        await Assert.That(() => AnthropicMessagesResponseEncoder.Write(new ArrayBufferWriter<byte>(), response))
            .Throws<NotSupportedException>();
    }

    [Test, Timeout(10_000)]
    public async Task NonMessageStopReasonsAreNotSilentlyEncoded(CancellationToken ct)
    {
        foreach (ConversationStopReason reason in Enum.GetValues<ConversationStopReason>().Append((ConversationStopReason)(-1)))
        {
            if (AnthropicToChatUnionFixture.EncodesStopReason(reason))
            {
                continue;
            }

            var response = new ConversationResponse(default, default, [], reason, default);
            await Assert.That(() => AnthropicMessagesResponseEncoder.Write(new ArrayBufferWriter<byte>(), response))
                .Throws<NotSupportedException>().Because(reason.ToString());
        }
    }

    [Test, Timeout(10_000)]
    public async Task NonFunctionToolCallKindsAreNotSilentlyEncoded(CancellationToken ct)
    {
        foreach (ConversationToolCallKind kind in Enum.GetValues<ConversationToolCallKind>().Append((ConversationToolCallKind)(-1)))
        {
            if (kind == ConversationToolCallKind.Function)
            {
                continue;
            }

            var tool = new ConversationPart.ToolCallPart(default, default, ConversationJson.FromOwned("{}"u8.ToArray()), kind);
            var response = new ConversationResponse(default, default, [tool], ConversationStopReason.EndTurn, default);
            await Assert.That(() => AnthropicMessagesResponseEncoder.Write(new ArrayBufferWriter<byte>(), response))
                .Throws<NotSupportedException>().Because(kind.ToString());
        }
    }
}
