using System;
using System.Buffers;
using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Ghcp.Kernel.Sse;

namespace Ghcp.Benchmarks;

/// <summary>
/// Parses a fixed SSE payload end to end through <see cref="SseFrameReader"/>. The payload mixes LF and
/// CRLF frames, multi-line <c>data</c>, <c>event</c> and <c>id</c>, and is built once so the measured
/// method only pays for the reader itself.
/// </summary>
[MemoryDiagnoser]
public class SseFrameReaderBenchmarks
{
    private const int FrameCount = 64;

    private readonly byte[] _payload = BuildPayload();

    [Benchmark]
    public int ParseWholePayload()
    {
        SequenceReader<byte> reader = new(new ReadOnlySequence<byte>(_payload));
        using SseFrameReader frameReader = new();
        int frames = 0;
        int bytes = 0;

        while (frameReader.TryRead(ref reader, out SseFrame frame))
        {
            bytes += frame.Data.Length;
            frames++;
        }

        if (frames != FrameCount)
        {
            throw new InvalidOperationException($"parsed {frames} of {FrameCount} frames");
        }

        return bytes;
    }

    private static byte[] BuildPayload()
    {
        StringBuilder builder = new();

        for (int index = 0; index < FrameCount; index++)
        {
            string newline = index % 2 == 0 ? "\n" : "\r\n";
            string number = index.ToString(CultureInfo.InvariantCulture);

            builder.Append("event: delta").Append(newline);
            builder.Append("id: ").Append(number).Append(newline);
            builder.Append("data: {\"index\":").Append(number).Append(",\"text\":\"chunk ").Append(number).Append("\"}").Append(newline);

            if (index % 4 == 0)
            {
                builder.Append("data: continuation ").Append(number).Append(newline);
            }

            builder.Append(newline);
        }

        return Encoding.UTF8.GetBytes(builder.ToString());
    }
}
