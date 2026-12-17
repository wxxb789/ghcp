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
        PipeWriter writer = response.BodyWriter;
        bool unprojectable = false;

        try
        {
            while (true)
            {
                ReadResult result = await reader.ReadAsync(cancellationToken);
                ReadOnlySequence<byte> buffer = result.Buffer;
                var outputs = new List<byte[]>();
                SequencePosition consumedPosition;
                {
                    var sequenceReader = new SequenceReader<byte>(buffer);
                    while (frameReader.TryRead(ref sequenceReader, out SseFrame frame, result.IsCompleted))
                    {
                        byte[]? output = ProjectFrame(frame, out bool stop);
                        if (stop)
                        {
                            unprojectable = true;
                            break;
                        }

                        if (output is not null)
                        {
                            outputs.Add(output);
                        }
                    }

                    consumedPosition = buffer.GetPosition(sequenceReader.Consumed);
                }

                reader.AdvanceTo(consumedPosition, buffer.End);

                foreach (byte[] output in outputs)
                {
                    await writer.WriteAsync(output, cancellationToken);
                }

                if (outputs.Count > 0)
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

    private static byte[]? ProjectFrame(SseFrame frame, out bool stop)
    {
        stop = false;
        if (frame.Data.IsEmpty)
        {
            return null;
        }

        if (frame.Data.Span.SequenceEqual("[DONE]"u8))
        {
            return Frame(frame, "data"u8.ToArray(), "[DONE]"u8.ToArray());
        }

        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(frame.Data, rejectDuplicateKeys: false);
        if (!parsed.Success || !CopilotChatFrameProjection.TryValidateStreamChunk(parsed.Root!, out _))
        {
            stop = true;
            return null;
        }

        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteDocument(
            parsed.Root!,
            frame.Data,
            parsed.HadBom,
            CopilotChatFrameProjection.StreamChunkOps());
        ReadOnlyMemory<byte> data = rewritten.Body;
        if (frame.Data.Span.IndexOf((byte)'\n') >= 0)
        {
            // Several data: lines are one JSON value; ghc-proxy JSON.stringify always re-emits
            // a single line, so a multi-line event is never byte-identical.
            parsed.Root!.Modified = true;
            data = JsonRewriteSerializer.Serialize(parsed.Root!);
        }

        return Frame(frame, "data"u8.ToArray(), data.ToArray());
    }

    private static byte[] Frame(SseFrame frame, byte[] prefix, byte[] data)
    {
        var buffer = new ArrayBufferWriter<byte>(data.Length + 48);
        if (frame.Id is not null)
        {
            Write(buffer, "id: "u8);
            Write(buffer, Encoding.UTF8.GetBytes(frame.Id));
            Write(buffer, "\n"u8);
        }

        if (!string.IsNullOrEmpty(frame.Event))
        {
            Write(buffer, "event: "u8);
            Write(buffer, Encoding.UTF8.GetBytes(frame.Event));
            Write(buffer, "\n"u8);
        }

        Write(buffer, prefix);
        Write(buffer, ": "u8);
        Write(buffer, data);
        Write(buffer, "\n\n"u8);
        return buffer.WrittenSpan.ToArray();
    }

    private static void Write(ArrayBufferWriter<byte> buffer, ReadOnlySpan<byte> value)
    {
        value.CopyTo(buffer.GetSpan(value.Length));
        buffer.Advance(value.Length);
    }

    private static Task WriteErrorAsync(HttpResponse response, string reason, CancellationToken cancellationToken)
    {
        byte[] body = ProxyErrorBody.Encode(reason, "error");
        response.StatusCode = 500;
        response.ContentType = "application/json";
        return response.Body.WriteAsync(body, cancellationToken).AsTask();
    }
}
