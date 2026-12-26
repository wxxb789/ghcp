using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Text;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Sse;

namespace Ghcp.Features.CopilotChatWire;

/// <summary>Response handling for the chat passthrough-patched tier (canonical-ir.md section 5, section E).</summary>
public sealed class CopilotChatResponseShaper
{
    private static readonly StreamPipeReaderOptions UpstreamReaderOptions = new(leaveOpen: true);

    public static async Task<bool> WriteNonStreamAsync(
        HttpResponse response,
        ReadOnlyMemory<byte> upstreamBody,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);

        if (!TryShapeNonStream(upstreamBody, out ReadOnlyMemory<byte> body, out string? error))
        {
            await WriteErrorAsync(response, error, cancellationToken);
            return false;
        }

        response.StatusCode = 200;
        response.ContentType = "application/json";
        await response.Body.WriteAsync(body, cancellationToken);
        return true;
    }

    internal static bool TryShapeNonStream(
        ReadOnlyMemory<byte> upstreamBody,
        out ReadOnlyMemory<byte> body,
        [NotNullWhen(false)] out string? error)
    {
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(upstreamBody, rejectDuplicateKeys: false);
        body = default;
        if (!parsed.Success)
        {
            error = "upstream response body is not valid JSON";
            return false;
        }

        if (!CopilotChatFrameProjection.TryValidateNonStream(parsed.Root!, out string reason))
        {
            error = reason;
            return false;
        }

        body = JsonStreamRewriter.RewriteDocument(
            parsed.Root!,
            upstreamBody,
            parsed.HadBom,
            CopilotChatFrameProjection.NonStreamOps()).Body;
        error = null;
        return true;
    }

    public static async Task<bool> WriteStreamAsync(
        HttpResponse response,
        Stream upstreamStream,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        CancellationToken clientAbort = response.HttpContext.RequestAborted;
        using CancellationTokenSource? linked = clientAbort.CanBeCanceled && cancellationToken.CanBeCanceled
            && clientAbort != cancellationToken
            ? CancellationTokenSource.CreateLinkedTokenSource(clientAbort, cancellationToken)
            : null;
        CancellationToken upstreamToken = linked?.Token ?? (cancellationToken.CanBeCanceled ? cancellationToken : clientAbort);
        var deadlineAbort = new SseOutput.DeadlineAbort(response);
        try
        {
            bool unprojectable = await WriteStreamAsync(
                response, upstreamStream, deadlineAbort, rewriteData: null, upstreamToken, clientAbort);
            return unprojectable;
        }
        finally
        {
            deadlineAbort.AbortIfRequested();
        }
    }

    internal static async Task<bool> WriteStreamAsync(
        HttpResponse response,
        Stream upstreamStream,
        SseOutput.DeadlineAbort deadlineAbort,
        Func<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>>? rewriteData,
        CancellationToken upstreamToken,
        CancellationToken clientAbort)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(upstreamStream);

        response.StatusCode = 200;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";

        PipeReader reader = PipeReader.Create(upstreamStream, UpstreamReaderOptions);
        // Both tiers of the Chat wire parse the upstream with the fetch event-stream grammar: the rule is a
        // property of the wire, not of the tier (canonical-ir.md section 6, contract section D).
        var frameReader = new SseFrameReader(SseFieldRule.FetchEventStream);
        using var projection = new CopilotChatStreamProjection();
        PipeWriter writer = response.BodyWriter;
        bool unprojectable = false;

        try
        {
            while (true)
            {
                ReadResult result = await reader.ReadAsync(upstreamToken);
                if (result.IsCanceled || clientAbort.IsCancellationRequested)
                {
                    reader.AdvanceTo(result.Buffer.Start, result.Buffer.End);
                    upstreamToken.ThrowIfCancellationRequested();
                    break;
                }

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

                        WriteFrame(writer, frame, (rewriteData?.Invoke(data) ?? data).Span);
                        wroteFrame = true;
                    }

                    consumedPosition = buffer.GetPosition(sequenceReader.Consumed);
                }

                reader.AdvanceTo(consumedPosition, buffer.End);

                if (wroteFrame)
                {
                    FlushResult flush = result.IsCompleted
                        // The upstream ended on this buffer: these frames complete the response, so
                        // only the client may interrupt them, never a deadline that just expired.
                        ? await SseOutput.FlushEndAsync(writer, clientAbort)
                        : await SseOutput.FlushAsync(writer, deadlineAbort, clientAbort, upstreamToken);
                    if (deadlineAbort.Requested)
                    {
                        // The deadline ended this response, even when the writer's aborted flush
                        // still reported a non-canceled result: the stream was truncated.
                        throw new OperationCanceledException(upstreamToken);
                    }

                    if (flush.IsCanceled || flush.IsCompleted)
                    {
                        // Past the deadline check a canceled or completed flush is the peer: the
                        // client stopped reading, which is not an upstream failure.
                        break;
                    }
                }

                if (unprojectable || result.IsCompleted)
                {
                    // The stream ended, but a deadline that aborted the final flush truncated it
                    // even when the writer reported a non-canceled flush. A clean EOF never
                    // re-checks a token that fires afterwards.
                    if (deadlineAbort.Requested)
                    {
                        throw new OperationCanceledException(upstreamToken);
                    }

                    break;
                }

                if (clientAbort.IsCancellationRequested)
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

    internal static Task WriteErrorAsync(HttpResponse response, string reason, CancellationToken cancellationToken)
    {
        byte[] body = ProxyErrorBody.Encode(reason, "error");
        response.StatusCode = 500;
        response.ContentType = "application/json";
        return response.Body.WriteAsync(body, cancellationToken).AsTask();
    }
}
