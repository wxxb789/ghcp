using System.Buffers;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Sse;

namespace Ghcp.CodecTests;

/// <summary>One case per Responses SSE stream: the decoded events as Anthropic client frames.</summary>
public sealed class MessagesToResponsesStreamTests
{
    public static IEnumerable<string> CaseNames() => MessagesToResponsesFixture.StreamCases();

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task StreamCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        string directory = MessagesToResponsesFixture.DirectoryPath("stream");
        byte[] upstream = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".upstream.sse"), ct);
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
        MessagesToResponsesFixture.AssertDeltasRegistered(caseName, meta.RootElement);

        var output = new ArrayBufferWriter<byte>();
        bool failed = false;
        using (var encoder = new AnthropicMessagesStreamEncoder(output))
        using (var frames = new SseFrameReader(SseFieldRule.FetchEventStream))
        {
            var decoder = new CopilotResponsesSseDecoder();
            var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(upstream));
            bool decoded = true;
            Action<ConversationStreamEvent> emit = item =>
            {
                encoder.Write(item);
                failed |= item.Kind == ConversationStreamEventKind.StreamFailed;
            };
            while (decoded && frames.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
            {
                decoded = decoder.DecodeFrame(frame.Event, frame.Data, emit);
            }

            decoder.Complete(emit);
        }

        List<(string Event, string Data)> expected = await MessagesToResponsesFixture.ReadEventsAsync(
            Path.Combine(directory, caseName + ".client.sse"), ct);
        List<(string Event, string Data)> actual = MessagesToResponsesFixture.Events(output.WrittenMemory);
        await Assert.That(failed).IsEqualTo(expected.Exists(static item => item.Event == "error")).Because(caseName);
        MessagesToResponsesFixture.AssertSameEvents(caseName, expected, actual);
    }
}
