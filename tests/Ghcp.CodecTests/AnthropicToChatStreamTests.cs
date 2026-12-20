using System.Buffers;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Sse;

namespace Ghcp.CodecTests;

public sealed class AnthropicToChatStreamTests
{
    public static IEnumerable<string> StreamCases() => AnthropicToChatResponseFixture.Names(stream: true);

    [Test, MethodDataSource(nameof(StreamCases)), Timeout(10_000)]
    public async Task StreamMatchesPinnedEvents(string name, CancellationToken ct)
    {
        using JsonDocument metadataDocument = AnthropicToChatResponseFixture.ReadMetadata(name);
        JsonElement metadata = metadataDocument.RootElement;
        byte[] upstream = AnthropicToChatResponseFixture.ReadUpstream(name, metadata);
        using var requestAbort = CancellationTokenSource.CreateLinkedTokenSource(ct);
        string? failureKind = metadata.TryGetProperty("failureKind", out JsonElement failure)
            ? failure.GetString()
            : null;
        using var source = new TestUpstreamStream(upstream, failureKind, requestAbort);
        var output = new ArrayBufferWriter<byte>();
        var effects = new List<string>();
        using var encoder = new AnthropicMessagesStreamEncoder(output);
        bool failed = await CopilotChatSseDecoder.DecodeAsync(
            _ => Task.FromResult<Stream>(source),
            encoder.Write,
            _ => ValueTask.CompletedTask,
            requestAbort.Token,
            effects.Add);

        byte[] expected = AnthropicToChatResponseFixture.ReadExpected(name, sse: true);
        List<TranslatedStreamFixtureEvent> events = ReadEvents(expected);
        await Assert.That(failed).IsEqualTo(events.Any(item => item.Event == "error"));
        await AssertEventsAsync(name, events, output.WrittenMemory);
        await AnthropicToChatResponseFixture.AssertEffectsAsync(metadata, effects);
    }

    [Test, Arguments(1), Arguments(7), Arguments(4096), Timeout(10_000)]
    public async Task ContiguousAndSegmentedFramesMatchPinnedEvents(int segmentSize, CancellationToken ct)
    {
        const string name = "conversation-text-escapes";
        using JsonDocument metadata = AnthropicToChatResponseFixture.ReadMetadata(name);
        byte[] upstream = AnthropicToChatResponseFixture.ReadUpstream(name, metadata.RootElement);
        byte[] expected = AnthropicToChatResponseFixture.ReadExpected(name, sse: true);
        var output = new ArrayBufferWriter<byte>();
        using (var frames = new SseFrameReader(SseFieldRule.FetchEventStream))
        using (var encoder = new AnthropicMessagesStreamEncoder(output))
        {
            var decoder = new CopilotChatSseDecoder();
            Action<ConversationStreamEvent> emit = encoder.Write;
            var reader = new SequenceReader<byte>(Segment(upstream, segmentSize));
            while (!ct.IsCancellationRequested && frames.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
            {
                if (!decoder.DecodeFrame(frame.Data, emit))
                {
                    break;
                }
            }

            decoder.Complete(emit);
        }

        await AssertEventsAsync(name, ReadEvents(expected), output.WrittenMemory);
    }

    [Test, Arguments(false, "An unexpected error occurred during streaming."),
        Arguments(true, "Upstream streaming request timed out. Please retry."), Timeout(10_000)]
    public async Task FailureOpeningTheUpstreamBodyWritesOnlyAnError(bool timeout, string message, CancellationToken ct)
    {
        var output = new ArrayBufferWriter<byte>();
        using var encoder = new AnthropicMessagesStreamEncoder(output);
        bool failed = await CopilotChatSseDecoder.DecodeAsync(
            _ => Task.FromException<Stream>(timeout ? new TimeoutException() : new IOException()),
            encoder.Write,
            _ => ValueTask.CompletedTask,
            ct);
        List<TranslatedStreamFixtureEvent> events = ReadEvents(output.WrittenMemory);
        await Assert.That(failed).IsTrue();
        await Assert.That(events.Count).IsEqualTo(1);
        await Assert.That(events[0].Event).IsEqualTo("error");
        JsonElement body = events[0].Data;
        await Assert.That(body.GetProperty("type").GetString()).IsEqualTo("error");
        JsonElement error = body.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("api_error");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo(message);
    }

    private static async Task AssertEventsAsync(
        string name,
        List<TranslatedStreamFixtureEvent> expected,
        ReadOnlyMemory<byte> output)
    {
        List<TranslatedStreamFixtureEvent> actual = ReadEvents(output);
        await Assert.That(actual.Count).IsEqualTo(expected.Count).Because(name);
        if (expected.Count == 0)
        {
            await Assert.That(output.IsEmpty).IsTrue();
        }

        for (int index = 0; index < expected.Count; index++)
        {
            await Assert.That(actual[index].Event).IsEqualTo(expected[index].Event).Because($"{name}, event {index}");
            await Assert.That(actual[index].Id).IsNull().Because($"{name}, event {index} must not forward upstream IDs");
            await Assert.That(actual[index].Retry).IsNull().Because($"{name}, event {index} must not forward upstream retry directives");
            await Assert.That(FixtureJson.CanonicalEqual(actual[index].Data, expected[index].Data)).IsTrue().Because(
                $"{name}, event {index}: expected {expected[index].Data.GetRawText()}; actual {actual[index].Data.GetRawText()}");
        }
    }

    private static List<TranslatedStreamFixtureEvent> ReadEvents(ReadOnlyMemory<byte> bytes)
    {
        using var frames = new SseFrameReader(SseFieldRule.Spec);
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(bytes));
        var events = new List<TranslatedStreamFixtureEvent>();
        while (frames.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
        {
            using JsonDocument json = JsonDocument.Parse(frame.Data);
            events.Add(new TranslatedStreamFixtureEvent(frame.Event, frame.Id, frame.Retry, json.RootElement.Clone()));
        }

        return events;
    }

    private readonly record struct TranslatedStreamFixtureEvent(string? Event, string? Id, int? Retry, JsonElement Data);

    private static ReadOnlySequence<byte> Segment(byte[] bytes, int segmentSize)
    {
        if (bytes.Length <= segmentSize)
        {
            return new ReadOnlySequence<byte>(bytes);
        }

        var first = new TranslatedSseSegment(bytes.AsMemory(0, segmentSize));
        TranslatedSseSegment last = first;
        for (int offset = segmentSize; offset < bytes.Length; offset += segmentSize)
        {
            last = last.Append(bytes.AsMemory(offset, Math.Min(segmentSize, bytes.Length - offset)));
        }

        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private sealed class TranslatedSseSegment : ReadOnlySequenceSegment<byte>
    {
        public TranslatedSseSegment(ReadOnlyMemory<byte> value) => Memory = value;

        public TranslatedSseSegment Append(ReadOnlyMemory<byte> value)
        {
            var next = new TranslatedSseSegment(value) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    private sealed class TestUpstreamStream(byte[] bytes, string? failureKind, CancellationTokenSource requestAbort)
        : MemoryStream(bytes, writable: false)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position < Length || failureKind is null)
            {
                return base.ReadAsync(buffer, cancellationToken);
            }

            return failureKind switch
            {
                "exception" => ValueTask.FromException<int>(new IOException("fixture upstream connection lost")),
                "timeout" => ValueTask.FromException<int>(new TimeoutException("fixture upstream read timed out")),
                "client-abort" => Abort(),
                _ => throw new InvalidDataException($"Unknown fixture failure kind {failureKind}."),
            };
        }

        private ValueTask<int> Abort()
        {
            requestAbort.Cancel();
            return ValueTask.FromCanceled<int>(requestAbort.Token);
        }
    }
}
