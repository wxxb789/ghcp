using System.Buffers;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.Messages;

public sealed class MessagesHandler
{
    private const int InitialBufferSize = 16 * 1024;

    private readonly GenerativePipelineRunner _runner;

    public MessagesHandler(GenerativePipelineRunner runner)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
    }

    public async Task HandleAsync(HttpContext context)
    {
        byte[]? buffer = null;
        int length = 0;

        try
        {
            buffer = ArrayPool<byte>.Shared.Rent(InitialBufferSize);
            System.IO.Pipelines.PipeReader reader = context.Request.BodyReader;

            while (true)
            {
                System.IO.Pipelines.ReadResult result = await reader.ReadAsync(context.RequestAborted);
                System.Buffers.ReadOnlySequence<byte> sequence = result.Buffer;
                int required = length + (int)sequence.Length;

                if (required > buffer.Length)
                {
                    byte[] larger = ArrayPool<byte>.Shared.Rent(required);
                    buffer.AsSpan(0, length).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
                    buffer = larger;
                }

                foreach (ReadOnlyMemory<byte> segment in sequence)
                {
                    segment.Span.CopyTo(buffer.AsSpan(length));
                    length += segment.Length;
                }

                reader.AdvanceTo(sequence.End);

                if (result.IsCompleted)
                {
                    break;
                }
            }

            _ = await _runner.ExecuteAsync(
                context,
                ClientProtocol.AnthropicMessages,
                buffer.AsMemory(0, length),
                context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Client abort: the connection is gone; write nothing.
        }
        catch (Exception ex)
        {
            ProxyError? error = ProxyErrorMapping.Map(ex, context.RequestAborted.IsCancellationRequested);
            if (error is null)
            {
                return;
            }

            if (context.Response.HasStarted)
            {
                context.Abort();
                return;
            }

            await AnthropicErrorEncoder.WriteAsync(context, error);
        }
        finally
        {
            if (buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }
    }
}
