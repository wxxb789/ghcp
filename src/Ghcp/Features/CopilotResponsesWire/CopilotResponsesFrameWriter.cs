using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using Ghcp.Kernel.Sse;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// Responses stream framing: Elysia `sse()` keeps `id:` when the parsed event has one (including
/// the empty string and NUL bytes), emits `event:` only for a non-empty value, writes each data
/// line as its own `data:` line and drops `retry:` and comments.
/// </summary>
public static class CopilotResponsesFrameWriter
{
    private static readonly byte[] EventPrefix = "event: "u8.ToArray();
    private static readonly byte[] IdPrefix = "id: "u8.ToArray();
    private static readonly byte[] DataPrefix = "data: "u8.ToArray();
    private static readonly byte[] LineFeed = "\n"u8.ToArray();

    public static void WriteFrame(PipeWriter writer, in SseFrame frame)
    {
        ArgumentNullException.ThrowIfNull(writer);
        WriteFrame(writer, frame.Event, frame.Id, frame.Data);
    }

    public static void WriteFrame(
        PipeWriter writer,
        string? eventName,
        string? id,
        ReadOnlyMemory<byte> data)
    {
        ArgumentNullException.ThrowIfNull(writer);

        WriteFrameHeaders(writer, eventName, id);
        WriteData(writer, data);
        writer.Write(LineFeed);
    }

    internal static void WriteFrame(
        PipeWriter writer,
        string? eventName,
        string? id,
        ReadOnlyMemory<byte> data,
        in ResponsesFrameEdits edits)
    {
        ArgumentNullException.ThrowIfNull(writer);
        WriteFrameHeaders(writer, eventName, id);
        WriteData(writer, data, edits);
        writer.Write(LineFeed);
    }

    public static byte[] FormatFrame(string? eventName, string? id, ReadOnlyMemory<byte> data)
    {
        var buffer = new ArrayBufferWriter<byte>(data.Length + 32);
        if (id is not null)
        {
            buffer.Write(IdPrefix);
            WriteText(buffer, id);
            buffer.Write(LineFeed);
        }

        if (!string.IsNullOrEmpty(eventName))
        {
            buffer.Write(EventPrefix);
            WriteText(buffer, eventName);
            buffer.Write(LineFeed);
        }

        WriteData(buffer, data);
        buffer.Write(LineFeed);
        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteData(IBufferWriter<byte> writer, ReadOnlyMemory<byte> data)
    {
        ReadOnlySpan<byte> span = data.Span;
        if (span.IsEmpty)
        {
            writer.Write(DataPrefix);
            writer.Write(LineFeed);
            return;
        }

        while (true)
        {
            int newline = span.IndexOf((byte)'\n');
            writer.Write(DataPrefix);
            if (newline < 0)
            {
                writer.Write(span);
                writer.Write(LineFeed);
                return;
            }

            writer.Write(span[..newline]);
            writer.Write(LineFeed);
            span = span[(newline + 1)..];
            if (span.IsEmpty)
            {
                writer.Write(DataPrefix);
                writer.Write(LineFeed);
                return;
            }
        }
    }

    private static void WriteFrameHeaders(PipeWriter writer, string? eventName, string? id)
    {
        if (id is not null)
        {
            writer.Write(IdPrefix);
            WriteText(writer, id);
            writer.Write(LineFeed);
        }

        if (!string.IsNullOrEmpty(eventName))
        {
            writer.Write(EventPrefix);
            WriteText(writer, eventName);
            writer.Write(LineFeed);
        }
    }

    private static void WriteData(
        IBufferWriter<byte> writer,
        ReadOnlyMemory<byte> data,
        in ResponsesFrameEdits edits)
    {
        bool lineStart = true;
        int position = 0;
        for (int index = 0; index < edits.Count; index++)
        {
            ResponsesFrameEdits.Edit edit = edits[index];
            if (edit.Start > position)
            {
                WriteDataChunk(writer, data.Span[position..edit.Start], ref lineStart);
            }

            if (edit.Value is not null)
            {
                WriteDataChunk(writer, Ghcp.Kernel.JsonRewrite.JsonRewriteNode.EncodeString(edit.Value), ref lineStart);
            }

            position = edit.End;
        }

        if (position < data.Length)
        {
            WriteDataChunk(writer, data.Span[position..], ref lineStart);
        }

        if (lineStart)
        {
            writer.Write(DataPrefix);
            writer.Write(LineFeed);
        }
        else
        {
            writer.Write(LineFeed);
        }
    }

    private static void WriteDataChunk(IBufferWriter<byte> writer, ReadOnlySpan<byte> span, ref bool lineStart)
    {
        while (!span.IsEmpty)
        {
            if (lineStart)
            {
                writer.Write(DataPrefix);
                lineStart = false;
            }

            int newline = span.IndexOf((byte)'\n');
            if (newline < 0)
            {
                writer.Write(span);
                return;
            }

            writer.Write(span[..newline]);
            writer.Write(LineFeed);
            span = span[(newline + 1)..];
            lineStart = true;
        }
    }

    private static void WriteText(IBufferWriter<byte> writer, string value)
    {
        int length = Encoding.UTF8.GetByteCount(value);
        Span<byte> destination = writer.GetSpan(length);
        Encoding.UTF8.GetBytes(value, destination);
        writer.Advance(length);
    }
}
