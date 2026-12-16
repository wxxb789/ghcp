using System.Buffers;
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
    public async Task DispatchesOnlyAfterTheBlankLine()
    {
        byte[] payload = await File.ReadAllBytesAsync(Path.Combine(FixtureDirectory, "lf-frames.sse"));
        int blankLine = IndexOfBlankLine(payload);

        await Assert.That(blankLine).IsGreaterThan(0);

        List<(int Index, SseFrame Frame)> frames = ReadWithOffsets(payload, chunkSize: 1);

        await Assert.That(frames.Count).IsEqualTo(2);
        await Assert.That(frames[0].Index).IsEqualTo(blankLine);
    }

    private static async Task AssertFixtureAsync(string name, int chunkSize)
    {
        byte[] payload = await File.ReadAllBytesAsync(Path.Combine(FixtureDirectory, name + ".sse"));
        string expectations = await File.ReadAllTextAsync(Path.Combine(FixtureDirectory, name + ".expect.json"));
        using JsonDocument document = JsonDocument.Parse(expectations);
        JsonElement[] expected = document.RootElement.GetProperty("frames").EnumerateArray().ToArray();

        List<SseFrame> frames = ReadAll(payload, chunkSize);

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

    private static List<SseFrame> ReadAll(byte[] payload, int chunkSize)
    {
        SseFrameReader reader = new();
        List<SseFrame> frames = [];
        int consumed = 0;
        int available = 0;

        while (available < payload.Length)
        {
            available = Math.Min(available + chunkSize, payload.Length);
            SequenceReader<byte> sequence = new(new ReadOnlySequence<byte>(payload, consumed, available - consumed));

            while (reader.TryRead(ref sequence, out SseFrame frame))
            {
                frames.Add(frame);
            }

            consumed += (int)sequence.Consumed;
        }

        return frames;
    }

    private static List<(int Index, SseFrame Frame)> ReadWithOffsets(byte[] payload, int chunkSize)
    {
        SseFrameReader reader = new();
        List<(int Index, SseFrame Frame)> frames = [];
        int consumed = 0;
        int available = 0;

        while (available < payload.Length)
        {
            available = Math.Min(available + chunkSize, payload.Length);
            SequenceReader<byte> sequence = new(new ReadOnlySequence<byte>(payload, consumed, available - consumed));

            while (reader.TryRead(ref sequence, out SseFrame frame))
            {
                frames.Add((available, frame));
            }

            consumed += (int)sequence.Consumed;
        }

        return frames;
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
}
