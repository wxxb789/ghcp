using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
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

    [Test, Timeout(10_000)]
    public async Task InvalidUtf8MidStreamFrameEmitsAStreamError(CancellationToken ct)
    {
        byte[] body =
        [
            .. Encoding.UTF8.GetBytes("data: {\"id\":\"c\",\"model\":\"m\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"ok\"}}]}\n\n"),
            .. Encoding.UTF8.GetBytes("data: {\"id\":\"c\",\"model\":\"m\",\"choices\":[{\"index\":0,\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call"),
            0xC3,
            0x28,
            .. Encoding.UTF8.GetBytes("\",\"function\":{\"name\":\"lookup\",\"arguments\":\"{}\"}}]}}]}\n\n"),
        ];
        var output = new ArrayBufferWriter<byte>();
        using var encoder = new AnthropicMessagesStreamEncoder(output);
        using var stream = new MemoryStream(body, writable: false);
        bool failed = await CopilotChatSseDecoder.DecodeAsync(
            _ => Task.FromResult<Stream>(stream),
            encoder.Write,
            _ => ValueTask.CompletedTask,
            ct);

        await Assert.That(failed).IsTrue();
        await Assert.That(Utf8.IsValid(output.WrittenSpan)).IsTrue();
        List<TranslatedStreamFixtureEvent> events = ReadEvents(output.WrittenMemory);
        await Assert.That(events.Count).IsGreaterThan(0);
        await Assert.That(events[^1].Event).IsEqualTo("error");
        JsonElement error = events[^1].Data.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("api_error");
        await Assert.That(error.GetProperty("message").GetString())
            .IsEqualTo("An unexpected error occurred during streaming.");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EquivalentToolLaneIndexSpellingsShareOneLane(CancellationToken ct)
    {
        const string sse = """
            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"call-1","function":{"name":"lookup","arguments":"{\"a\":"}}]}}]}

            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{"tool_calls":[{"index":0.0,"function":{"arguments":"1"}}]}}]}

            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{"tool_calls":[{"index":0e0,"function":{"arguments":"}"}}]}}]}

            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}

            data: [DONE]

            """;
        var started = new List<int>();
        var arguments = new StringBuilder();
        int failed = 0;
        var decoder = new CopilotChatSseDecoder();
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(sse)));
        Action<ConversationStreamEvent> emit = item =>
        {
            switch (item.Kind)
            {
                case ConversationStreamEventKind.PartStarted:
                    started.Add(item.Index);
                    break;
                case ConversationStreamEventKind.ToolArgumentsDelta:
                    arguments.Append(item.Text.Decode());
                    break;
                case ConversationStreamEventKind.StreamFailed:
                    failed++;
                    break;
            }
        };
        while (frames.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
        {
            if (!decoder.DecodeFrame(frame.Data, emit))
            {
                break;
            }
        }
        decoder.Complete(emit);

        await Assert.That(failed).IsEqualTo(0);
        await Assert.That(started.SequenceEqual([0])).IsTrue();
        await Assert.That(arguments.ToString()).IsEqualTo("{\"a\":1}");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnstartedToolLaneDoesNotCloseAnOpenTextBlock(CancellationToken ct)
    {
        const string sse = """
            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{"content":"a"}}]}

            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"call-1"}]}}]}

            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{"content":"b"}}]}

            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"name":"lookup","arguments":"{}"}}]}}]}

            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}

            data: [DONE]

            """;
        var events = new List<string>();
        var decoder = new CopilotChatSseDecoder();
        Action<ConversationStreamEvent> emit = item =>
        {
            switch (item.Kind)
            {
                case ConversationStreamEventKind.PartStarted:
                    events.Add($"start:{item.Index}:{item.PartKind}");
                    break;
                case ConversationStreamEventKind.TextDelta:
                    events.Add($"text:{item.Index}:{item.Text.Decode()}");
                    break;
                case ConversationStreamEventKind.ToolArgumentsDelta:
                    events.Add($"args:{item.Index}:{item.Text.Decode()}");
                    break;
                case ConversationStreamEventKind.PartCompleted:
                    events.Add($"stop:{item.Index}");
                    break;
                case ConversationStreamEventKind.StreamFailed:
                    events.Add("failed");
                    break;
            }
        };
        using (var frames = new SseFrameReader(SseFieldRule.FetchEventStream))
        {
            var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(sse)));
            while (frames.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
            {
                if (!decoder.DecodeFrame(frame.Data, emit))
                {
                    break;
                }
            }
        }
        decoder.Complete(emit);

        await Assert.That(events.SequenceEqual(
        [
            "start:0:Text", "text:0:a", "text:0:b", "stop:0",
            "start:1:ToolCall", "args:1:{}", "stop:1",
        ])).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ClosedToolLaneDoesNotCloseALaterTextBlock(CancellationToken ct)
    {
        const string sse = """
            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{"content":"before"}}]}

            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"call-1","function":{"name":"lookup","arguments":"{}"}}]}}]}

            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}

            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{"content":"after"}}]}

            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"more"}}]}}]}

            data: [DONE]

            """;
        var events = new List<string>();
        var decoder = new CopilotChatSseDecoder();
        Action<ConversationStreamEvent> emit = item =>
        {
            switch (item.Kind)
            {
                case ConversationStreamEventKind.PartStarted:
                    events.Add($"start:{item.Index}:{item.PartKind}");
                    break;
                case ConversationStreamEventKind.TextDelta:
                    events.Add($"text:{item.Index}:{item.Text.Decode()}");
                    break;
                case ConversationStreamEventKind.ToolArgumentsDelta:
                    events.Add($"args:{item.Index}:{item.Text.Decode()}");
                    break;
                case ConversationStreamEventKind.PartCompleted:
                    events.Add($"stop:{item.Index}");
                    break;
                case ConversationStreamEventKind.StreamFailed:
                    events.Add("failed");
                    break;
            }
        };
        using (var frames = new SseFrameReader(SseFieldRule.FetchEventStream))
        {
            var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(sse)));
            while (frames.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
            {
                if (!decoder.DecodeFrame(frame.Data, emit))
                {
                    break;
                }
            }
        }
        decoder.Complete(emit);

        await Assert.That(events.SequenceEqual(
        [
            "start:0:Text", "text:0:before", "stop:0",
            "start:1:ToolCall", "args:1:{}", "stop:1",
            "start:2:Text", "text:2:after", "stop:2",
        ])).IsTrue().Because(string.Join("|", events));
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StreamUsageTrailerPreservesMissingNullAndZeroCacheRead(CancellationToken ct)
    {
        string[] details =
        [
            string.Empty,
            ",\"prompt_tokens_details\":{}",
            ",\"prompt_tokens_details\":{\"cached_tokens\":null}",
            ",\"prompt_tokens_details\":{\"cached_tokens\":0}",
        ];
        foreach (string detail in details)
        {
            string sse =
                "data: {\"id\":\"c\",\"model\":\"m\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"hi\"}}]}\n\n"
                + "data: {\"id\":\"c\",\"model\":\"m\",\"choices\":[],\"usage\":{\"prompt_tokens\":11,\"completion_tokens\":3"
                + detail + "}}\n\n"
                + "data: [DONE]\n\n";
            var output = new ArrayBufferWriter<byte>();
            using var encoder = new AnthropicMessagesStreamEncoder(output);
            var decoder = new CopilotChatSseDecoder();
            using (var frames = new SseFrameReader(SseFieldRule.FetchEventStream))
            {
                var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(sse)));
                while (frames.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
                {
                    if (!decoder.DecodeFrame(frame.Data, encoder.Write))
                    {
                        break;
                    }
                }
            }

            List<TranslatedStreamFixtureEvent> events = ReadEvents(output.WrittenMemory);
            JsonElement usage = events.Single(item => item.Event == "message_delta").Data.GetProperty("usage");
            await Assert.That(usage.GetProperty("input_tokens").GetInt32()).IsEqualTo(11).Because(detail);
            bool present = usage.TryGetProperty("cache_read_input_tokens", out JsonElement cached);
            bool expectedNull = detail.Contains("\"cached_tokens\":null", StringComparison.Ordinal);
            bool expectedZero = detail.Contains("\"cached_tokens\":0", StringComparison.Ordinal);
            await Assert.That(present).IsEqualTo(expectedNull || expectedZero).Because(detail);
            if (expectedNull)
            {
                await Assert.That(cached.ValueKind).IsEqualTo(JsonValueKind.Null).Because(detail);
            }
            else if (expectedZero)
            {
                await Assert.That(cached.GetInt32()).IsEqualTo(0).Because(detail);
            }
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DecodeAsyncDisposesTheStreamFromTheFactory(CancellationToken ct)
    {
        byte[] sse = Encoding.UTF8.GetBytes(
            "data: {\"id\":\"c\",\"model\":\"m\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"hi\"}}]}\n\n");
        var stream = new DisposalTrackingStream(sse);

        bool failed = await CopilotChatSseDecoder.DecodeAsync(
            _ => Task.FromResult<Stream>(stream),
            _ => { },
            _ => ValueTask.CompletedTask,
            ct);

        await Assert.That(failed).IsFalse();
        await Assert.That(stream.Disposed).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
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

    private sealed class DisposalTrackingStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            Disposed = true;
            return base.DisposeAsync();
        }
    }
}
