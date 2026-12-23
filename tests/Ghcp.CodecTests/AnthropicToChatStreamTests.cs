using System.Buffers;
using System.IO.Pipelines;
using System.Net.Sockets;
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
        bool failed;
        try
        {
            failed = await CopilotChatSseDecoder.DecodeAsync(
                _ => Task.FromResult<Stream>(source),
                encoder.Write,
                FlushOpen,
                requestAbort.Token,
                effects.Add);
        }
        catch (OperationCanceledException) when (requestAbort.IsCancellationRequested)
        {
            // A canceled wait for the next frame is the client abort the caller classifies, never a
            // clean end of stream; the frames delivered before it must still match the oracle.
            failed = false;
        }

        byte[] expected = AnthropicToChatResponseFixture.ReadExpected(name, metadata);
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
        byte[] expected = AnthropicToChatResponseFixture.ReadExpected(name, metadata.RootElement);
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
            FlushOpen,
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
    public async Task FailureOpeningTheBodyWithIOExceptionWrappedSocketTimeoutWritesTimeoutError(CancellationToken ct)
    {
        var failure = new IOException("read failed", new SocketException((int)SocketError.TimedOut));
        var output = new ArrayBufferWriter<byte>();
        using var encoder = new AnthropicMessagesStreamEncoder(output);
        bool failed = await CopilotChatSseDecoder.DecodeAsync(
            _ => Task.FromException<Stream>(failure),
            encoder.Write,
            FlushOpen,
            ct);
        List<TranslatedStreamFixtureEvent> events = ReadEvents(output.WrittenMemory);

        await Assert.That(failed).IsTrue();
        await Assert.That(events.Count).IsEqualTo(1);
        await Assert.That(events[0].Event).IsEqualTo("error");
        await Assert.That(events[0].Data.GetProperty("error").GetProperty("message").GetString())
            .IsEqualTo("Upstream streaming request timed out. Please retry.");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    [Arguments("io")]
    [Arguments("socket")]
    [Arguments("disposed")]
    public async Task DeadlineTeardownWhileOpeningTheBodyThrowsCancellation(string kind, CancellationToken ct)
    {
        using var deadline = new CancellationTokenSource();
        Exception failure = kind switch
        {
            "io" => new IOException("teardown failed"),
            "socket" => new SocketException((int)SocketError.ConnectionReset),
            _ => new ObjectDisposedException("upstream response"),
        };
        var output = new ArrayBufferWriter<byte>();
        using var encoder = new AnthropicMessagesStreamEncoder(output);

        await Assert.ThrowsAsync<OperationCanceledException>(() => CopilotChatSseDecoder.DecodeAsync(
            _ =>
            {
                deadline.Cancel();
                return Task.FromException<Stream>(failure);
            },
            encoder.Write,
            FlushOpen,
            deadline.Token));

        // A teardown under the deadline is never reported as a clean end of stream.
        await Assert.That(output.WrittenMemory.IsEmpty).IsTrue();
    }

    [Test, Timeout(10_000)]
    [Arguments("io")]
    [Arguments("socket")]
    [Arguments("disposed")]
    public async Task DeadlineTeardownWhileReadingTheBodyThrowsCancellation(string kind, CancellationToken ct)
    {
        using var deadline = new CancellationTokenSource();
        Exception failure = kind switch
        {
            "io" => new IOException("teardown failed"),
            "socket" => new SocketException((int)SocketError.ConnectionReset),
            _ => new ObjectDisposedException("upstream response"),
        };
        using var stream = new DeadlineFailingStream(deadline, failure);
        var output = new ArrayBufferWriter<byte>();
        using var encoder = new AnthropicMessagesStreamEncoder(output);

        await Assert.ThrowsAsync<OperationCanceledException>(() => CopilotChatSseDecoder.DecodeAsync(
            _ => Task.FromResult<Stream>(stream),
            encoder.Write,
            FlushOpen,
            deadline.Token));

        await Assert.That(stream.Disposed).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task DeadlineAtTheFinalEndOfStreamStillDeliversTheReceivedFinish(CancellationToken ct)
    {
        using var deadline = new CancellationTokenSource();
        // The finish frame ends with bare CRs, so the frame reader holds it until the final block.
        byte[] body = Encoding.UTF8.GetBytes(
            "data: {\"id\":\"c\",\"model\":\"m\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"ok\"}}]}\n\n"
            + "data: {\"id\":\"c\",\"model\":\"m\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\r\r");
        var output = new ArrayBufferWriter<byte>();
        using var encoder = new AnthropicMessagesStreamEncoder(output);
        using var stream = new EofRacingStream(body, deadline);

        bool failed = await CopilotChatSseDecoder.DecodeAsync(
            _ => Task.FromResult<Stream>(stream),
            encoder.Write,
            FlushOpen,
            deadline.Token);

        // The deadline fires as the upstream reports its end of stream, with the finish frame already
        // in the final buffer: the frame it delivered is decoded instead of reported as a cut.
        List<TranslatedStreamFixtureEvent> events = ReadEvents(output.WrittenMemory);
        await Assert.That(failed).IsFalse();
        await Assert.That(events.Any(item => item.Event == "error")).IsFalse();
        await Assert.That(events[^1].Event).IsEqualTo("message_stop");
    }

    [Test, Timeout(10_000)]
    public async Task DeadlineAtTheFinalEndOfStreamStillDeliversTheDoneCompletion(CancellationToken ct)
    {
        using var deadline = new CancellationTokenSource();
        // The [DONE] marker ends with bare CRs, so the frame reader holds it until the final block:
        // it completes the stream without any earlier finish_reason frame.
        byte[] body = Encoding.UTF8.GetBytes(
            "data: {\"id\":\"c\",\"model\":\"m\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"ok\"}}]}\n\n"
            + "data: [DONE]\r\r");
        var output = new ArrayBufferWriter<byte>();
        using var encoder = new AnthropicMessagesStreamEncoder(output);
        using var stream = new EofRacingStream(body, deadline);

        bool failed = await CopilotChatSseDecoder.DecodeAsync(
            _ => Task.FromResult<Stream>(stream),
            encoder.Write,
            FlushOpen,
            deadline.Token);

        // The deadline fires as the upstream reports its end of stream with the [DONE] marker in the
        // final buffer: that marker already ended the stream cleanly, so it is not reported as a cut.
        List<TranslatedStreamFixtureEvent> events = ReadEvents(output.WrittenMemory);
        await Assert.That(failed).IsFalse();
        await Assert.That(events.Any(item => item.Event == "error")).IsFalse();
        await Assert.That(events[^1].Event).IsEqualTo("message_stop");
    }

    [Test, Timeout(10_000)]
    public async Task MalformedChunkErrorFlushStaysUnderTheTotalDeadline(CancellationToken ct)
    {
        using var deadline = new CancellationTokenSource();
        byte[] body = Encoding.UTF8.GetBytes("data: {\"id\":\n\n");
        var output = new ArrayBufferWriter<byte>();
        using var encoder = new AnthropicMessagesStreamEncoder(output);
        CancellationToken supervised = default;
        bool finalFlush = false;

        bool failed = await CopilotChatSseDecoder.DecodeAsync(
            _ => Task.FromResult<Stream>(new MemoryStream(body, writable: false)),
            item =>
            {
                encoder.Write(item);
                if (item.Kind == ConversationStreamEventKind.StreamFailed)
                {
                    deadline.Cancel();
                }
            },
            token =>
            {
                supervised = token;
                return FlushOpen(token);
            },
            deadline.Token,
            flushFinal: () =>
            {
                finalFlush = true;
                return FlushOpen(ct);
            });

        // A malformed chunk fails the stream while the upstream is still open, so its error frame is
        // flushed through the deadline-supervised path, never the clean end-of-stream one.
        await Assert.That(failed).IsTrue();
        await Assert.That(finalFlush).IsFalse();
        await Assert.That(supervised.IsCancellationRequested).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task EmptyDataLineBeforeDoneCompletesCleanly(CancellationToken ct)
    {
        string sse =
            "data: {\"id\":\"c\",\"model\":\"m\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"hi\"}}]}\n\n"
            + "data:\n"
            + "data: [DONE]\n\n";
        var output = new ArrayBufferWriter<byte>();
        using (var encoder = new AnthropicMessagesStreamEncoder(output))
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(sse), writable: false))
        {
            bool failed = await CopilotChatSseDecoder.DecodeAsync(
                _ => Task.FromResult<Stream>(stream),
                encoder.Write,
                FlushOpen,
                ct);
            await Assert.That(failed).IsFalse();
        }

        List<TranslatedStreamFixtureEvent> events = ReadEvents(output.WrittenMemory);
        await Assert.That(events.Any(item => item.Event == "error")).IsFalse();
        await Assert.That(events.Any(item => item.Event == "message_delta")).IsTrue();
        await Assert.That(events[^1].Event).IsEqualTo("message_stop");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InvalidUtf8MidStreamFrameUsesReplacementCharacterAndContinues(CancellationToken ct)
    {
        byte[] body =
        [
            .. Encoding.UTF8.GetBytes("data: {\"id\":\"c\",\"model\":\"m\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"ok\"}}]}\n\n"),
            .. Encoding.UTF8.GetBytes("data: {\"id\":\"c\",\"model\":\"m\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"bad"),
            0xC3,
            0x28,
            .. Encoding.UTF8.GetBytes("\"}}]}\n\n"),
            .. Encoding.UTF8.GetBytes("data: {\"id\":\"c\",\"model\":\"m\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\" tail\"},\"finish_reason\":\"stop\"}]}\n\n"),
        ];
        var output = new ArrayBufferWriter<byte>();
        using var encoder = new AnthropicMessagesStreamEncoder(output);
        using var stream = new MemoryStream(body, writable: false);
        bool failed = await CopilotChatSseDecoder.DecodeAsync(
            _ => Task.FromResult<Stream>(stream),
            encoder.Write,
            FlushOpen,
            ct);

        await Assert.That(failed).IsFalse();
        List<TranslatedStreamFixtureEvent> events = ReadEvents(output.WrittenMemory);
        await Assert.That(events.Count).IsGreaterThan(0);
        await Assert.That(events.Any(item => item.Event == "error")).IsFalse();
        string text = string.Concat(events
            .Where(item => item.Event == "content_block_delta" && item.Data.GetProperty("delta").GetProperty("type").GetString() == "text_delta")
            .Select(item => item.Data.GetProperty("delta").GetProperty("text").GetString()));
        await Assert.That(text).IsEqualTo("okbad\uFFFD( tail");
        await Assert.That(events[^1].Event).IsEqualTo("message_stop");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Arguments("-0", "0.0", "0e0"), Arguments("2147483648", "2147483648.0", "2147483648e0"),
     Arguments("1.25", "1.250", "125e-2"), Arguments("9007199254740992", "9007199254740993", "9.007199254740992e15"),
     Timeout(10_000)]
    public async Task EquivalentToolLaneIndexSpellingsShareOneLane(
        string firstIndex, string secondIndex, string thirdIndex, CancellationToken ct)
    {
        string sse = $$$"""
            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{"tool_calls":[{"index":{{{firstIndex}}},"id":"call-1","function":{"name":"lookup","arguments":"{\"a\":"}}]}}]}

            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{"tool_calls":[{"index":{{{secondIndex}}},"function":{"arguments":"1"}}]}}]}

            data: {"id":"c","model":"m","choices":[{"index":0,"delta":{"tool_calls":[{"index":{{{thirdIndex}}},"function":{"arguments":"}"}}]}}]}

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

    [Test, Arguments("""{"id":null,"model":null,"choices":[],"usage":{"prompt_tokens":11,"completion_tokens":3}}"""),
     Arguments("""{"choices":[],"id":17,"model":{"ignored":true},"usage":{"prompt_tokens":11,"completion_tokens":3}}"""),
     Timeout(10_000)]
    public async Task UsageOnlyTrailerIgnoresUnusedMetadata(string trailer, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var output = new ArrayBufferWriter<byte>();
        using var encoder = new AnthropicMessagesStreamEncoder(output);
        var decoder = new CopilotChatSseDecoder();
        Action<ConversationStreamEvent> emit = encoder.Write;
        decoder.DecodeFrame("""{"id":"c","model":"m","choices":[{"index":0,"delta":{"content":"hi"},"finish_reason":"length"}]}"""u8.ToArray(), emit);
        decoder.DecodeFrame(Encoding.UTF8.GetBytes(trailer), emit);
        decoder.DecodeFrame("[DONE]"u8.ToArray(), emit);

        List<TranslatedStreamFixtureEvent> events = ReadEvents(output.WrittenMemory);
        await Assert.That(events.Select(static item => item.Event).SequenceEqual(
            ["message_start", "content_block_start", "content_block_delta", "content_block_stop", "message_delta", "message_stop"])).IsTrue();
        JsonElement completion = events[^2].Data;
        await Assert.That(completion.GetProperty("delta").GetProperty("stop_reason").GetString()).IsEqualTo("max_tokens");
        JsonElement usage = completion.GetProperty("usage");
        await Assert.That(usage.GetProperty("input_tokens").GetInt32()).IsEqualTo(11);
        await Assert.That(usage.GetProperty("output_tokens").GetInt32()).IsEqualTo(3);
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
            FlushOpen,
            ct);

        await Assert.That(failed).IsFalse();
        await Assert.That(stream.Disposed).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static ValueTask<FlushResult> FlushOpen(CancellationToken _) =>
        ValueTask.FromResult(new FlushResult(isCanceled: false, isCompleted: false));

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

    /// <summary>Hands over the body, then ends the stream while the deadline fires.</summary>
    private sealed class EofRacingStream(byte[] payload, CancellationTokenSource deadline) : Stream
    {
        private int _reads;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _reads) == 1)
            {
                payload.AsSpan().CopyTo(buffer.Span);
                return ValueTask.FromResult(payload.Length);
            }

            // The deadline fires at the instant the upstream reports its end of stream.
            deadline.Cancel();
            return ValueTask.FromResult(0);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Reports the deadline teardown as a bare failure instead of a cancellation.</summary>
    private sealed class DeadlineFailingStream(CancellationTokenSource deadline, Exception failure) : Stream
    {
        public bool Disposed { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            deadline.Cancel();
            return ValueTask.FromException<int>(failure);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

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
