using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Sse;

namespace Ghcp.CodecTests;

public sealed class RequestBufferLeaseTests
{
    [Test, Timeout(10_000)]
    public async Task TextReadFailsAfterRelease(CancellationToken ct)
    {
        using RequestBufferLease lease = await RentAsync("\"borrowed\""u8.ToArray(), ct);
        ConversationText text = ReadText(lease.Borrow());
        await Assert.That(text.Decode()).IsEqualTo("borrowed");

        lease.Dispose();

        await Assert.That(() => text.Decode()).Throws<ObjectDisposedException>();
        await Assert.That(() => text.IsEmpty).Throws<ObjectDisposedException>();
    }

    [Test, Timeout(10_000)]
    public async Task ReleasedRequestCannotBeDecodedOrReadFromTheDecodedConversation(CancellationToken ct)
    {
        using RequestBufferLease lease = await RentAsync(
            """{"model":"claude-sonnet-5","max_tokens":2,"messages":[{"role":"user","content":"borrowed"}]}"""u8.ToArray(), ct);
        AnthropicMessagesRequestFacts facts = AnthropicMessagesRequestValidator.Validate(lease.Memory, "application/json").Facts!;
        var context = new CopilotRequestContext();
        ConversationRequest request = AnthropicMessagesRequestDecoder.Decode(lease, facts, facts.Model, context);
        var content = (ConversationPart.TextPart)request.Turns[0].Parts[0];
        await Assert.That(content.Text.Decode()).IsEqualTo("borrowed");

        lease.Dispose();
        await Assert.That(() => AnthropicMessagesRequestDecoder.Decode(lease, facts, facts.Model, context)).Throws<ObjectDisposedException>();
        await Assert.That(() => content.Text.Decode()).Throws<ObjectDisposedException>();
    }

    [Test, Timeout(10_000)]
    public async Task TextWriteFailsAfterRelease(CancellationToken ct)
    {
        using RequestBufferLease lease = await RentAsync("\"\""u8.ToArray(), ct);
        ConversationText text = ReadText(lease.Borrow());
        await Assert.That(text.IsEmpty).IsTrue();

        lease.Dispose();

        using var writer = new Utf8JsonWriter(new ArrayBufferWriter<byte>());
        await Assert.That(() => text.WriteTo(writer)).Throws<ObjectDisposedException>();
        await Assert.That(() => text.WriteJsTo(writer)).Throws<ObjectDisposedException>();
    }

    [Test, Timeout(10_000)]
    public async Task DecoderBorrowFailsAfterRelease(CancellationToken ct)
    {
        using RequestBufferLease lease = await RentAsync(" {\"nested\":[1,null]} "u8.ToArray(), ct);
        ConversationJson source = lease.Borrow();
        ConversationJson nested = ReadRaw(source);
        await Assert.That(Encoding.UTF8.GetString(nested.Span)).IsEqualTo("{\"nested\":[1,null]}");

        lease.Dispose();

        await Assert.That(() => lease.Memory).Throws<ObjectDisposedException>();
        await Assert.That(() => lease.Borrow()).Throws<ObjectDisposedException>();
        await Assert.That(() => ReadRaw(source)).Throws<ObjectDisposedException>();
        await Assert.That(() => nested.Memory).Throws<ObjectDisposedException>();
    }

    [Test, Timeout(10_000)]
    public async Task PreviouslyObtainedMemoryViewFailsSpanAccessAfterRelease(CancellationToken ct)
    {
        using RequestBufferLease lease = await RentAsync("{\"nested\":[1,null]}"u8.ToArray(), ct);
        ConversationJson source = lease.Borrow();
        ConversationJson nested = ReadRaw(source);
        ReadOnlyMemory<byte> borrowed = lease.Memory;
        ReadOnlyMemory<byte> slice = nested.Memory;
        ReadOnlyMemory<byte> nestedSlice = nested.Memory.Slice(1, 6);
        await Assert.That(Encoding.UTF8.GetString(slice.Span)).IsEqualTo("{\"nested\":[1,null]}");

        void ReadSpan(ReadOnlyMemory<byte> memory) => _ = memory.Span;

        lease.Dispose();

        await Assert.That(() => ReadSpan(borrowed)).Throws<ObjectDisposedException>();
        await Assert.That(() => ReadSpan(slice)).Throws<ObjectDisposedException>();
        await Assert.That(() => ReadSpan(nestedSlice)).Throws<ObjectDisposedException>();
    }

    [Test, Timeout(10_000)]
    public async Task LinearizesRequestAcrossPipeSegments(CancellationToken ct)
    {
        string text = new string('x', 16384) + "α😀end";
        byte[] source = Encoding.UTF8.GetBytes("\"" + text + "\"");
        using RequestBufferLease lease = await RentAsync(source, ct, segmentSize: 103);

        await Assert.That(lease.Memory.Span.SequenceEqual(source)).IsTrue();
        await Assert.That(ReadText(lease.Borrow()).Decode()).IsEqualTo(text);
    }

    [Test, Timeout(10_000)]
    public async Task PreservesBufferedPrefixWhenLeaseGrows(CancellationToken cancellationToken)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 16, resumeWriterThreshold: 8));
        byte[] prefix = Encoding.UTF8.GetBytes("\"keep this prefix:");
        byte[] tail = Encoding.UTF8.GetBytes(new string('t', 20000) + "\"");
        Task producer = WriteChunksAsync(pipe.Writer, prefix, tail, cancellationToken);

        try
        {
            using RequestBufferLease lease = await RequestBufferLease.ReadAsync(pipe.Reader, cancellationToken);
            await Assert.That(lease.Memory.Span.SequenceEqual([.. prefix, .. tail])).IsTrue();
        }
        finally
        {
            await pipe.Reader.CompleteAsync();
            await producer;
        }
    }

    [Test, Timeout(10_000)]
    public async Task BorrowedSseTextRetainsQuotedTokenAcrossPipeSegments(CancellationToken ct)
    {
        string fixture = Path.Combine(FixtureJson.FixtureDirectory("Conversation"), "conversation-text-escapes.sse");
        byte[] input = await File.ReadAllBytesAsync(fixture, ct);
        PipeReader pipe = PipeReader.Create(Segment(input, size: 1));
        try
        {
            ReadResult result = await pipe.ReadAsync(ct);
            var sequence = new SequenceReader<byte>(result.Buffer);
            using var frameReader = new SseFrameReader();
            AssertFrame(frameReader, ref sequence, out SseFrame frame);
            ConversationText text = ReadText(ConversationJson.BorrowFrame(frame.Data));
            string originalSpelling = WriteText(text);
            var retained = ConversationText.FromOwned(text.Decode());

            AssertFrame(frameReader, ref sequence, out SseFrame next);
            string nextText = ReadText(ConversationJson.BorrowFrame(next.Data)).Decode();
            pipe.AdvanceTo(sequence.Position);

            await Assert.That(originalSpelling).IsEqualTo("\"\\u00e9 \\uD83D\\uDE00 \\uD800 \\uDC00 \\\" \\\\ \\t \\b \\n \\r \\f Ω\"");
            await Assert.That(retained.Decode()).IsEqualTo("é 😀 \uD800 \uDC00 \" \\ \t \b \n \r \f Ω");
            await Assert.That(nextText).IsEqualTo("next");
        }
        finally
        {
            await pipe.CompleteAsync();
        }
    }

    [Test, Timeout(10_000)]
    public async Task ReplacedRentalDoesNotReviveReleasedText(CancellationToken ct)
    {
        using RequestBufferLease first = await RentAsync("\"first\""u8.ToArray(), ct);
        ConversationText stale = ReadText(first.Borrow());
        first.Dispose();

        using RequestBufferLease replacement = await RentAsync("\"second\""u8.ToArray(), ct);
        await Assert.That(ReadText(replacement.Borrow()).Decode()).IsEqualTo("second");
        await Assert.That(() => stale.Decode()).Throws<ObjectDisposedException>();
    }

    [Test, Timeout(10_000)]
    public async Task TransportMemoryIsArrayBackedAndPinnableWhileLeaseIsAlive(CancellationToken ct)
    {
        using RequestBufferLease lease = await RentAsync(" {\"nested\":true} "u8.ToArray(), ct);
        ReadOnlyMemory<byte> transport = lease.TransportMemory(1);

        await Assert.That(transport.Length).IsEqualTo(lease.Memory.Length - 1);
        await Assert.That(MemoryMarshal.TryGetArray(transport, out ArraySegment<byte> segment)).IsTrue();
        await Assert.That(segment.Offset).IsEqualTo(1);
        using (MemoryHandle pin = transport.Pin())
        {
            _ = pin;
        }
        await Assert.That(transport.Span.SequenceEqual("{\"nested\":true} "u8)).IsTrue();
        await Assert.That(() => lease.TransportMemory(-1)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => lease.TransportMemory(lease.Memory.Length + 1)).Throws<ArgumentOutOfRangeException>();

        lease.Dispose();
        await Assert.That(() => lease.TransportMemory(0)).Throws<ObjectDisposedException>();
    }

    private static async Task<RequestBufferLease> RentAsync(byte[] body, CancellationToken ct, int segmentSize = int.MaxValue)
    {
        PipeReader pipe = PipeReader.Create(Segment(body, segmentSize));
        try
        {
            return await RequestBufferLease.ReadAsync(pipe, ct);
        }
        finally
        {
            await pipe.CompleteAsync();
        }
    }

    private static async Task WriteChunksAsync(PipeWriter writer, byte[] prefix, byte[] tail, CancellationToken cancellationToken)
    {
        try
        {
            await writer.WriteAsync(prefix, cancellationToken);
            await writer.WriteAsync(tail, cancellationToken);
        }
        finally
        {
            await writer.CompleteAsync();
        }
    }

    private static ConversationText ReadText(ConversationJson json)
    {
        var reader = new Utf8JsonReader(json.Span);
        if (!reader.Read() || reader.TokenType != JsonTokenType.String)
        {
            throw new InvalidDataException("Expected a JSON string fixture.");
        }

        return ConversationText.FromToken(json, ref reader);
    }

    private static ConversationJson ReadRaw(ConversationJson json)
    {
        var reader = new Utf8JsonReader(json.Span);
        reader.Read();
        return json.ReadValue(ref reader);
    }

    private static string WriteText(ConversationText text)
    {
        var output = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(output);
        text.WriteTo(writer);
        writer.Flush();
        return Encoding.UTF8.GetString(output.WrittenSpan);
    }

    private static void AssertFrame(SseFrameReader reader, scoped ref SequenceReader<byte> sequence, out SseFrame frame)
    {
        if (!reader.TryRead(ref sequence, out frame, isFinalBlock: true))
        {
            throw new InvalidDataException("Expected an SSE frame in fixture.");
        }
    }

    private static ReadOnlySequence<byte> Segment(byte[] bytes, int size)
    {
        int firstLength = Math.Min(bytes.Length, size);
        var first = new ConversationLeaseTestSegment(bytes.AsMemory(0, firstLength));
        ConversationLeaseTestSegment last = first;
        for (int offset = firstLength; offset < bytes.Length;)
        {
            int length = Math.Min(size, bytes.Length - offset);
            last = last.Append(bytes.AsMemory(offset, length));
            offset += length;
        }

        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private sealed class ConversationLeaseTestSegment : ReadOnlySequenceSegment<byte>
    {
        internal ConversationLeaseTestSegment(ReadOnlyMemory<byte> data) => Memory = data;

        internal ConversationLeaseTestSegment Append(ReadOnlyMemory<byte> data)
        {
            var next = new ConversationLeaseTestSegment(data) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}
