using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.Sse;

namespace Ghcp.CodecTests;

public sealed class SseFrameReaderTests
{
    private static string FixtureDirectory => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Sse");

    [Test]
    public async Task ReadsLfFrames()
    {
        await AssertFixtureAsync("lf-frames", chunkSize: int.MaxValue);
    }

    [Test]
    public async Task ReadsCrLfFrames()
    {
        await AssertFixtureAsync("crlf-frames", chunkSize: int.MaxValue);
    }

    [Test]
    public async Task ReadsMultiLineDataAndIgnoresUnknownFields()
    {
        await AssertFixtureAsync("multiline-data", chunkSize: int.MaxValue);
    }

    [Test]
    public async Task SkipsCommentOnlyDispatches()
    {
        await AssertFixtureAsync("comments", chunkSize: int.MaxValue);
    }

    [Test]
    public async Task ReadsTheSameFramesWhenBytesArriveOneByOne()
    {
        await AssertFixtureAsync("lf-frames", chunkSize: 1);
    }

    [Test]
    public async Task StripsOnlyTheLeadingBom()
    {
        await AssertFixtureAsync("bom-prefix", chunkSize: 1, segmentSize: 1);
    }

    [Test]
    public async Task ReadsBareCrFrames()
    {
        await AssertFixtureAsync("bare-cr", chunkSize: 1, segmentSize: 3);
    }

    [Test]
    public async Task ReadsAFrameWhoseFieldsAndUtf8ValuesSpanSegments()
    {
        await AssertFixtureAsync("segmented-frame", chunkSize: int.MaxValue, segmentSize: 1);
    }

    [Test]
    public async Task SkipsMetadataOnlyFramesAndClearsTheirFields()
    {
        await AssertFixtureAsync("data-less", chunkSize: int.MaxValue);
    }

    [Test]
    public async Task DispatchesEmptyDataAndPreservesEmptyLines()
    {
        await AssertFixtureAsync("empty-data", chunkSize: int.MaxValue);
    }

    [Test, Timeout(10_000)]
    public async Task FetchEventStreamDoesNotInsertNewlineAfterEmptyData(CancellationToken ct)
    {
        byte[] payload = Encoding.UTF8.GetBytes("data:\ndata: [DONE]\n\n");

        string Read(SseFieldRule rule)
        {
            using SseFrameReader reader = new(rule);
            var sequence = new SequenceReader<byte>(new ReadOnlySequence<byte>(payload));
            return reader.TryRead(ref sequence, out SseFrame frame, isFinalBlock: true)
                ? Encoding.UTF8.GetString(frame.Data.Span)
                : "<none>";
        }

        string fetch = Read(SseFieldRule.FetchEventStream);
        string spec = Read(SseFieldRule.Spec);

        await Assert.That(fetch).IsEqualTo("[DONE]");
        await Assert.That(spec).IsEqualTo("\n[DONE]");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task DispatchesTheLastEventWhenTheStreamEndsWithCrCr()
    {
        await AssertFixtureAsync("eof-cr-cr", chunkSize: 1, segmentSize: 1);
    }

    [Test]
    public async Task DispatchesTheLastEventWhenTheStreamEndsWithLfLf()
    {
        await AssertFixtureAsync("eof-lf-lf", chunkSize: 1, segmentSize: 1);
    }

    [Test]
    public async Task DispatchesTheLastEventWhenTheStreamEndsWithCrLfCrLf()
    {
        await AssertFixtureAsync("eof-crlf-crlf", chunkSize: 1, segmentSize: 1);
    }

    [Test]
    public async Task DiscardsAnEventThatNeverReachesItsBlankLine()
    {
        await AssertFixtureAsync("eof-unterminated", chunkSize: 1, segmentSize: 1);
    }

    [Test]
    public async Task NeedsTheFinalBlockFlagToCompleteATrailingCr()
    {
        ReadOnlySequence<byte> payload = Segment("data: one\n\ndata: tail\r\r"u8.ToArray(), segmentSize: 1);
        using SseFrameReader reader = new();
        SequenceReader<byte> streaming = new(payload);

        bool firstDispatched = reader.TryRead(ref streaming, out SseFrame first);
        string firstData = Encoding.UTF8.GetString(first.Data.Span);
        bool tailBeforeEof = reader.TryRead(ref streaming, out _);
        bool tailAtEof = reader.TryRead(ref streaming, out SseFrame tail, isFinalBlock: true);
        string tailData = Encoding.UTF8.GetString(tail.Data.Span);

        await Assert.That(firstDispatched).IsTrue();
        await Assert.That(firstData).IsEqualTo("one");
        await Assert.That(tailBeforeEof).IsFalse();
        await Assert.That(tailAtEof).IsTrue();
        await Assert.That(tailData).IsEqualTo("tail");
    }

    [Test]
    public async Task DispatchesOnlyAfterTheBlankLine()
    {
        byte[] payload = await File.ReadAllBytesAsync(Path.Combine(FixtureDirectory, "lf-frames.sse"));
        int blankLine = IndexOfBlankLine(payload);

        await Assert.That(blankLine).IsGreaterThan(0);

        List<long> offsets = ReadWithOffsets(Segment(payload, segmentSize: 3), chunkSize: 1);

        await Assert.That(offsets.Count).IsEqualTo(2);
        await Assert.That(offsets[0]).IsEqualTo((long)blankLine);
    }

    [Test]
    public async Task LeavesTheLineUnconsumedUntilCrLfIsComplete()
    {
        ReadOnlySequence<byte> payload = Segment("data: x\r\n\r\n"u8.ToArray(), segmentSize: 1);
        using SseFrameReader reader = new();

        SequenceReader<byte> partialLine = new(payload.Slice(0, "data: x\r"u8.Length));
        bool frameBeforeLineFeed = reader.TryRead(ref partialLine, out _);
        long consumedBeforeLineFeed = partialLine.Consumed;

        SequenceReader<byte> partialDispatch = new(payload.Slice(0, payload.Length - 1));
        bool frameBeforeBlankLineFeed = reader.TryRead(ref partialDispatch, out _);
        long consumedBeforeBlankLineFeed = partialDispatch.Consumed;

        SequenceReader<byte> rest = new(payload.Slice(partialDispatch.Position));
        bool dispatched = reader.TryRead(ref rest, out SseFrame frame);
        string data = Encoding.UTF8.GetString(frame.Data.Span);
        bool consumedBlankLine = rest.End;

        await Assert.That(frameBeforeLineFeed).IsFalse();
        await Assert.That(consumedBeforeLineFeed).IsEqualTo(0L);
        await Assert.That(frameBeforeBlankLineFeed).IsFalse();
        await Assert.That(consumedBeforeBlankLineFeed).IsEqualTo((long)"data: x\r\n"u8.Length);
        await Assert.That(dispatched).IsTrue();
        await Assert.That(data).IsEqualTo("x");
        await Assert.That(consumedBlankLine).IsTrue();
    }

    [Test]
    public async Task PreservesEarlierDataWhenThePayloadGrows()
    {
        string longLine = new('x', 5000);
        byte[] payload = Encoding.UTF8.GetBytes($"data: first\ndata: {longLine}\ndata: last\n\ndata: next\n\n");

        List<FrameSnapshot> frames = ReadAll(Segment(payload, segmentSize: 64), chunkSize: 137);

        await Assert.That(frames.Count).IsEqualTo(2);
        await Assert.That(frames[0].Data).IsEqualTo($"first\n{longLine}\nlast");
        await Assert.That(frames[1].Data).IsEqualTo("next");
    }

    [Test, Timeout(10_000)]
    public async Task FetchEventStreamModeSkipsNewlineAfterEmptyDataLine(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        byte[] payload = "data:\ndata: [DONE]\n\n"u8.ToArray();

        using var fetchReader = new SseFrameReader(SseFieldRule.FetchEventStream);
        var fetchSequence = new SequenceReader<byte>(new ReadOnlySequence<byte>(payload));
        bool fetchDispatched = fetchReader.TryRead(ref fetchSequence, out SseFrame fetchFrame, isFinalBlock: true);
        string fetchData = Encoding.UTF8.GetString(fetchFrame.Data.Span);

        using var specReader = new SseFrameReader(SseFieldRule.Spec);
        var specSequence = new SequenceReader<byte>(new ReadOnlySequence<byte>(payload));
        bool specDispatched = specReader.TryRead(ref specSequence, out SseFrame specFrame, isFinalBlock: true);
        string specData = Encoding.UTF8.GetString(specFrame.Data.Span);

        await Assert.That(fetchDispatched).IsTrue();
        await Assert.That(fetchData).IsEqualTo("[DONE]");
        await Assert.That(specDispatched).IsTrue();
        await Assert.That(specData).IsEqualTo("\n[DONE]");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static async Task AssertFixtureAsync(string name, int chunkSize, int segmentSize = int.MaxValue)
    {
        byte[] payload = await File.ReadAllBytesAsync(Path.Combine(FixtureDirectory, name + ".sse"));
        string expectations = await File.ReadAllTextAsync(Path.Combine(FixtureDirectory, name + ".expect.json"));
        using JsonDocument document = JsonDocument.Parse(expectations);
        JsonElement[] expected = document.RootElement.GetProperty("frames").EnumerateArray().ToArray();

        List<FrameSnapshot> frames = ReadAll(Segment(payload, segmentSize), chunkSize);

        await Assert.That(frames.Count).IsEqualTo(expected.Length);

        for (int index = 0; index < expected.Length; index++)
        {
            JsonElement frame = expected[index];

            await Assert.That(frames[index].Event).IsEqualTo(NullableString(frame, "event"));
            await Assert.That(frames[index].Id).IsEqualTo(NullableString(frame, "id"));
            await Assert.That(frames[index].Retry).IsEqualTo(NullableInt(frame, "retry"));
            await Assert.That(frames[index].Data).IsEqualTo(frame.GetProperty("data").GetString());
        }
    }

    private static string? NullableString(JsonElement frame, string property) =>
        frame.GetProperty(property).ValueKind == JsonValueKind.Null ? null : frame.GetProperty(property).GetString();

    private static int? NullableInt(JsonElement frame, string property) =>
        frame.GetProperty(property).ValueKind == JsonValueKind.Null ? null : frame.GetProperty(property).GetInt32();

    private static List<FrameSnapshot> ReadAll(ReadOnlySequence<byte> payload, int chunkSize) =>
        ReadChunks(payload, chunkSize, static (frame, _) =>
            new FrameSnapshot(frame.Event, frame.Id, frame.Retry, Encoding.UTF8.GetString(frame.Data.Span)));

    private static List<long> ReadWithOffsets(ReadOnlySequence<byte> payload, int chunkSize) =>
        ReadChunks(payload, chunkSize, static (_, available) => available);

    private static List<T> ReadChunks<T>(ReadOnlySequence<byte> payload, int chunkSize, FrameProjection<T> project)
    {
        using SseFrameReader reader = new();
        List<T> frames = [];
        SequencePosition start = payload.Start;
        SequencePosition end = start;
        long available = 0;

        while (available < payload.Length)
        {
            long added = Math.Min(payload.Length - available, chunkSize);
            available += added;
            end = payload.GetPosition(added, end);
            bool lastChunk = available >= payload.Length;
            SequenceReader<byte> sequence = new(payload.Slice(start, end));

            while (reader.TryRead(ref sequence, out SseFrame frame, lastChunk))
            {
                frames.Add(project(frame, available));
            }

            start = sequence.Position;
        }

        return frames;
    }

    private static ReadOnlySequence<byte> Segment(byte[] payload, int segmentSize)
    {
        if (payload.Length <= segmentSize)
        {
            return new ReadOnlySequence<byte>(payload);
        }

        SseSegment first = new(payload.AsMemory(0, segmentSize));
        SseSegment last = first;
        for (int offset = segmentSize; offset < payload.Length;)
        {
            int length = Math.Min(segmentSize, payload.Length - offset);
            last = last.Append(payload.AsMemory(offset, length));
            offset += length;
        }

        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    /// <summary>Returns the offset one past the empty line that dispatches the first frame.</summary>
    private static int IndexOfBlankLine(byte[] payload)
    {
        for (int index = 1; index < payload.Length; index++)
        {
            if (payload[index] == (byte)'\n' && payload[index - 1] == (byte)'\n')
            {
                return index + 1;
            }
        }

        return -1;
    }

    private delegate T FrameProjection<T>(SseFrame frame, long available);

    private readonly record struct FrameSnapshot(string? Event, string? Id, int? Retry, string Data);

    private sealed class SseSegment : ReadOnlySequenceSegment<byte>
    {
        public SseSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public SseSegment Append(ReadOnlyMemory<byte> memory)
        {
            SseSegment next = new(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}
