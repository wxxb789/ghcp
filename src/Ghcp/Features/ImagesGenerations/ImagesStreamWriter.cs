using System.Buffers;
using System.IO.Pipelines;
using System.Net.Sockets;
using System.Text;
using Ghcp.Features.RequestActivity;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Sse;
using Microsoft.AspNetCore.Http;

namespace Ghcp.Features.ImagesGenerations;

/// <summary>
/// Forwards image SSE frames unchanged (Elysia id/event/data order, multi-line data preserved) and
/// turns a mid-stream upstream failure into exactly one error event frame.
/// </summary>
public static class ImagesStreamWriter
{
    private static readonly byte[] IdPrefix = "id: "u8.ToArray();
    private static readonly byte[] EventPrefix = "event: "u8.ToArray();
    private static readonly byte[] DataPrefix = "data: "u8.ToArray();
    private static readonly byte[] LineFeed = "\n"u8.ToArray();
    private static readonly byte[] BlankLine = "\n"u8.ToArray();
    private static readonly byte[] TimeoutErrorFrame =
        "event: error\ndata: {\"error\":{\"type\":\"timeout_error\",\"message\":\"Upstream image request timed out.\"}}\n\n"u8.ToArray();
    private static readonly byte[] ServerErrorFrame =
        "event: error\ndata: {\"error\":{\"type\":\"server_error\",\"message\":\"Upstream image stream failed.\"}}\n\n"u8.ToArray();

    public static void WriteFrame(
        IBufferWriter<byte> writer,
        string? id,
        string? eventName,
        ReadOnlyMemory<byte> data)
    {
        ArgumentNullException.ThrowIfNull(writer);
        WriteMetadata(writer, id, eventName);
        WriteData(writer, data);
    }

    public static void WriteErrorFrame(IBufferWriter<byte> writer, bool timeout)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Write(timeout ? TimeoutErrorFrame : ServerErrorFrame);
    }

    public static async Task CopyFramesAsync(Stream source, Stream destination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        PipeWriter output = PipeWriter.Create(destination, new StreamPipeWriterOptions(leaveOpen: true));
        await PumpAsync(source, output, flush: true, cancellationToken);
    }

    public static async Task WriteStreamAsync(
        UpstreamExchange exchange,
        HttpResponse response,
        CancellationToken clientAbort,
        RequestActivityRecorder? recorder = null)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        ArgumentNullException.ThrowIfNull(response);
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        await response.StartAsync(clientAbort);
        PipeWriter output = response.BodyWriter;
        Stream upstream;
        try
        {
            upstream = await exchange.Response.Content.ReadAsStreamAsync(exchange.Token);
        }
        catch (Exception error)
        {
            await EmitFailureAsync(output, error, exchange.Token.IsCancellationRequested, recorder, clientAbort);
            return;
        }

        await PumpAsync(upstream, output, flush: true, recorder, clientAbort, exchange.Token);
    }

    private static async Task PumpAsync(
        Stream source,
        PipeWriter output,
        bool flush,
        CancellationToken cancellationToken)
    {
        PipeReader reader = PipeReader.Create(source, new StreamPipeReaderOptions(leaveOpen: true));
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        try
        {
            while (true)
            {
                ReadResult result = await reader.ReadAsync(cancellationToken);
                ReadOnlySequence<byte> buffer = result.Buffer;
                bool wrote = false;
                SequencePosition consumed;
                {
                    var sequenceReader = new SequenceReader<byte>(buffer);
                    while (frames.TryRead(ref sequenceReader, out SseFrame frame, result.IsCompleted))
                    {
                        if (SkipFrame(in frame))
                        {
                            continue;
                        }

                        WriteFrame(output, frame.Id, frame.Event, frame.Data);
                        wrote = true;
                    }

                    consumed = sequenceReader.Position;
                }

                reader.AdvanceTo(consumed, buffer.End);
                if (wrote && flush)
                {
                    FlushResult flushed = await output.FlushAsync(cancellationToken);
                    if (flushed.IsCanceled || flushed.IsCompleted)
                    {
                        break;
                    }
                }

                if (result.IsCanceled || result.IsCompleted)
                {
                    break;
                }
            }
        }
        finally
        {
            await reader.CompleteAsync();
        }
    }

    private static async Task PumpAsync(
        Stream source,
        PipeWriter output,
        bool flush,
        RequestActivityRecorder? recorder,
        CancellationToken clientAbort,
        CancellationToken upstreamToken)
    {
        PipeReader reader = PipeReader.Create(source, new StreamPipeReaderOptions(leaveOpen: true));
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        try
        {
            while (true)
            {
                ReadResult result;
                try
                {
                    result = await reader.ReadAsync(upstreamToken);
                }
                catch (Exception error)
                {
                    if (clientAbort.IsCancellationRequested)
                    {
                        return;
                    }

                    await EmitFailureAsync(output, error, upstreamToken.IsCancellationRequested, recorder, clientAbort);
                    return;
                }

                if (result.IsCanceled)
                {
                    reader.AdvanceTo(result.Buffer.Start, result.Buffer.End);
                    if (!clientAbort.IsCancellationRequested)
                    {
                        await EmitFailureAsync(
                            output,
                            new OperationCanceledException(upstreamToken),
                            upstreamToken.IsCancellationRequested,
                            recorder,
                            clientAbort);
                    }

                    return;
                }

                ReadOnlySequence<byte> buffer = result.Buffer;
                bool wroteFrame = false;
                SequencePosition consumed;
                {
                    var sequenceReader = new SequenceReader<byte>(buffer);
                    while (frames.TryRead(ref sequenceReader, out SseFrame frame, result.IsCompleted))
                    {
                        if (SkipFrame(in frame))
                        {
                            continue;
                        }

                        WriteFrame(output, frame.Id, frame.Event, frame.Data);
                        wroteFrame = true;
                    }

                    consumed = sequenceReader.Position;
                }

                reader.AdvanceTo(consumed, buffer.End);
                if (wroteFrame)
                {
                    FlushResult flushed;
                    try
                    {
                        flushed = await output.FlushAsync(upstreamToken);
                    }
                    catch (OperationCanceledException) when (clientAbort.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception error)
                    {
                        if (clientAbort.IsCancellationRequested)
                        {
                            return;
                        }

                        await EmitFailureAsync(
                            output,
                            error,
                            upstreamToken.IsCancellationRequested,
                            recorder,
                            clientAbort);
                        return;
                    }

                    if (flushed.IsCanceled)
                    {
                        if (!clientAbort.IsCancellationRequested)
                        {
                            await EmitFailureAsync(
                                output,
                                new OperationCanceledException(upstreamToken),
                                upstreamToken.IsCancellationRequested,
                                recorder,
                                clientAbort);
                        }

                        return;
                    }

                    if (flushed.IsCompleted)
                    {
                        return;
                    }
                }

                if (clientAbort.IsCancellationRequested)
                {
                    return;
                }

                if (result.IsCompleted)
                {
                    return;
                }
            }
        }
        finally
        {
            await reader.CompleteAsync();
        }
    }

    private static Task EmitFailureAsync(
        PipeWriter output,
        Exception error,
        bool tokenCanceled,
        RequestActivityRecorder? recorder,
        CancellationToken clientAbort)
    {
        if (clientAbort.IsCancellationRequested)
        {
            return Task.CompletedTask;
        }

        bool timeout = IsTimeoutLike(error, tokenCanceled);
        WriteErrorFrame(output, timeout);
        recorder?.RecordError(RequestErrorSanitizer.SanitizeObservedError(error, "HTTP", timeout ? 504 : 500));
        return FlushBestEffortAsync(output, clientAbort);
    }

    private static async Task FlushBestEffortAsync(PipeWriter output, CancellationToken clientAbort)
    {
        try
        {
            _ = await output.FlushAsync(clientAbort.IsCancellationRequested ? CancellationToken.None : clientAbort);
        }
        catch (Exception)
        {
            // The response is already committed; a failed error-frame flush ends the stream cleanly.
        }
    }

    private static bool IsTimeoutLike(Exception error, bool tokenCanceled) =>
        ProxyErrorMapping.IsTimeoutLike(error)
        || (tokenCanceled && error is not OperationCanceledException
            && error is IOException or HttpRequestException or SocketException or ObjectDisposedException)
        || error is OperationCanceledException { InnerException: TimeoutException };

    private static bool SkipFrame(in SseFrame frame) =>
        frame.Id is null && frame.Event is null && frame.Data.IsEmpty;

    private static void WriteMetadata(IBufferWriter<byte> writer, string? id, string? eventName)
    {
        if (id is not null)
        {
            writer.Write(IdPrefix);
            WriteText(writer, id);
            writer.Write(LineFeed);
        }

        if (eventName is not null)
        {
            writer.Write(EventPrefix);
            WriteText(writer, eventName);
            writer.Write(LineFeed);
        }
    }

    private static void WriteData(IBufferWriter<byte> writer, ReadOnlyMemory<byte> data)
    {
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

    private static void WriteText(IBufferWriter<byte> writer, string value)
    {
        int length = Encoding.UTF8.GetByteCount(value);
        Span<byte> destination = writer.GetSpan(length);
        Encoding.UTF8.GetBytes(value, destination);
        writer.Advance(length);
    }
}
