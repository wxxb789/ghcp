using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using Ghcp.Kernel.Sse;

namespace Ghcp.Features.CopilotMessagesWire;

/// <summary>
/// Native Messages stream framing: Elysia `sse()` writes `event:` only for a non-empty value and
/// always `data: ...` plus a blank line. Multi-line data is emitted as one `data:` line per original
/// line (delta messages-sse-multiline).
/// </summary>
public static class CopilotMessagesFrameWriter
{
    private static readonly byte[] EventPrefix = "event: "u8.ToArray();
    private static readonly byte[] DataPrefix = "data: "u8.ToArray();
    private static readonly byte[] LineFeed = "\n"u8.ToArray();
    private static readonly byte[] BlankLine = "\n"u8.ToArray();

    public static void WriteFrame(PipeWriter writer, in SseFrame frame)
    {
        ArgumentNullException.ThrowIfNull(writer);
        WriteFrame(writer, frame.Event, frame.Data);
    }

    public static void WriteFrame(PipeWriter writer, string? eventName, ReadOnlyMemory<byte> data)
    {
        ArgumentNullException.ThrowIfNull(writer);

        if (!string.IsNullOrEmpty(eventName))
        {
            writer.Write(EventPrefix);
            WriteText(writer, eventName);
            writer.Write(LineFeed);
        }

        ReadOnlySpan<byte> span = data.Span;
        if (span.IsEmpty)
        {
            writer.Write(DataPrefix);
            writer.Write(LineFeed);
        }
        else
        {
            while (true)
            {
                int newline = span.IndexOf((byte)'\n');
                writer.Write(DataPrefix);
                if (newline < 0)
                {
                    writer.Write(span);
                    writer.Write(LineFeed);
                    break;
                }

                writer.Write(span[..newline]);
                writer.Write(LineFeed);
                span = span[(newline + 1)..];
                if (span.IsEmpty)
                {
                    writer.Write(DataPrefix);
                    writer.Write(LineFeed);
                    break;
                }
            }
        }

        writer.Write(BlankLine);
    }

    public static byte[] FormatFrame(string? eventName, ReadOnlyMemory<byte> data)
    {
        var buffer = new ArrayBufferWriter<byte>(data.Length + 32);
        if (!string.IsNullOrEmpty(eventName))
        {
            buffer.Write(EventPrefix);
            WriteText(buffer, eventName);
            buffer.Write(LineFeed);
        }

        ReadOnlySpan<byte> span = data.Span;
        if (span.IsEmpty)
        {
            buffer.Write(DataPrefix);
            buffer.Write(LineFeed);
        }
        else
        {
            while (true)
            {
                int newline = span.IndexOf((byte)'\n');
                buffer.Write(DataPrefix);
                if (newline < 0)
                {
                    buffer.Write(span);
                    buffer.Write(LineFeed);
                    break;
                }

                buffer.Write(span[..newline]);
                buffer.Write(LineFeed);
                span = span[(newline + 1)..];
                if (span.IsEmpty)
                {
                    buffer.Write(DataPrefix);
                    buffer.Write(LineFeed);
                    break;
                }
            }
        }

        buffer.Write(BlankLine);
        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteText(IBufferWriter<byte> writer, string value)
    {
        int length = Encoding.UTF8.GetByteCount(value);
        Span<byte> destination = writer.GetSpan(length);
        Encoding.UTF8.GetBytes(value, destination);
        writer.Advance(length);
    }
}
