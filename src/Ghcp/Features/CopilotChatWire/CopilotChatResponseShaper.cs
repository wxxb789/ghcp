using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Sse;

namespace Ghcp.Features.CopilotChatWire;

/// <summary>Response handling for the chat passthrough-patched tier (canonical-ir.md section 5, section E).</summary>
public sealed class CopilotChatResponseShaper
{
    public static async Task<bool> WriteNonStreamAsync(
        HttpResponse response,
        ReadOnlyMemory<byte> upstreamBody,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);

        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(upstreamBody, rejectDuplicateKeys: false);
        if (!parsed.Success)
        {
            await WriteErrorAsync(response, "upstream response body is not valid JSON", cancellationToken);
            return false;
        }

        if (!CopilotChatFrameProjection.TryValidateNonStream(parsed.Root!, out string reason))
        {
            await WriteErrorAsync(response, reason, cancellationToken);
            return false;
        }

        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteDocument(
            parsed.Root!,
            upstreamBody,
            parsed.HadBom,
            CopilotChatFrameProjection.NonStreamOps());

        response.StatusCode = 200;
        response.ContentType = "application/json";
        await response.Body.WriteAsync(rewritten.Body, cancellationToken);
        return true;
    }

    public static async Task<bool> WriteStreamAsync(
        HttpResponse response,
        Stream upstreamStream,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(upstreamStream);

        response.StatusCode = 200;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";

        PipeReader reader = PipeReader.Create(upstreamStream);
        var frameReader = new SseFrameReader();
        using var projection = new CopilotChatStreamProjection();
        PipeWriter writer = response.BodyWriter;
        bool unprojectable = false;

        try
        {
            while (true)
            {
                ReadResult result = await reader.ReadAsync(cancellationToken);
                ReadOnlySequence<byte> buffer = result.Buffer;
                bool wroteFrame = false;
                SequencePosition consumedPosition;
                {
                    var sequenceReader = new SequenceReader<byte>(buffer);
                    while (frameReader.TryRead(ref sequenceReader, out SseFrame frame, result.IsCompleted))
                    {
                        if (frame.Data.IsEmpty)
                        {
                            continue;
                        }

                        ReadOnlyMemory<byte> data = frame.Data;
                        if (!data.Span.SequenceEqual("[DONE]"u8) && !projection.TryProject(frame.Data, out data))
                        {
                            unprojectable = true;
                            break;
                        }

                        WriteFrame(writer, frame, data.Span);
                        wroteFrame = true;
                    }

                    consumedPosition = buffer.GetPosition(sequenceReader.Consumed);
                }

                reader.AdvanceTo(consumedPosition, buffer.End);

                if (wroteFrame)
                {
                    await writer.FlushAsync(cancellationToken);
                }

                if (unprojectable || result.IsCompleted)
                {
                    break;
                }

                if (response.HttpContext.RequestAborted.IsCancellationRequested)
                {
                    break;
                }
            }
        }
        finally
        {
            frameReader.Dispose();
            await reader.CompleteAsync();
        }

        return unprojectable;
    }

    private static void WriteFrame(PipeWriter writer, SseFrame frame, ReadOnlySpan<byte> data)
    {
        if (frame.Id is not null)
        {
            writer.Write("id: "u8);
            WriteText(writer, frame.Id);
            writer.Write("\n"u8);
        }

        if (!string.IsNullOrEmpty(frame.Event))
        {
            writer.Write("event: "u8);
            WriteText(writer, frame.Event);
            writer.Write("\n"u8);
        }

        writer.Write("data: "u8);
        writer.Write(data);
        writer.Write("\n\n"u8);
    }

    private static void WriteText(PipeWriter writer, string value)
    {
        int length = Encoding.UTF8.GetBytes(value, writer.GetSpan(Encoding.UTF8.GetMaxByteCount(value.Length)));
        writer.Advance(length);
    }

    private static Task WriteErrorAsync(HttpResponse response, string reason, CancellationToken cancellationToken)
    {
        byte[] body = ProxyErrorBody.Encode(reason, "error");
        response.StatusCode = 500;
        response.ContentType = "application/json";
        return response.Body.WriteAsync(body, cancellationToken).AsTask();
    }
}
