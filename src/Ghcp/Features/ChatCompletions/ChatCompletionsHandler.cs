using System.Buffers;
using System.IO.Pipelines;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.ChatCompletions;

public sealed class ChatCompletionsHandler
{
    private const int InitialBufferSize = 16 * 1024;

    private readonly CopilotUpstreamAccess _access;

    public ChatCompletionsHandler(UpstreamDispatcher dispatcher, CopilotUpstream upstream)
    {
        _access = new CopilotUpstreamAccess(dispatcher, upstream);
    }

    public async Task HandleAsync(HttpContext context)
    {
        byte[]? buffer = null;
        int length = 0;

        try
        {
            buffer = ArrayPool<byte>.Shared.Rent(InitialBufferSize);
            PipeReader reader = context.Request.BodyReader;

            while (true)
            {
                ReadResult result = await reader.ReadAsync(context.RequestAborted);
                ReadOnlySequence<byte> sequence = result.Buffer;
                int required = length + (int)sequence.Length;

                if (required > buffer.Length)
                {
                    byte[] larger = ArrayPool<byte>.Shared.Rent(required);
                    buffer.AsSpan(0, length).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(buffer);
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

            PassthroughDecision decision = PassthroughDecision.ForForwardRaw(
                ClientProtocol.OpenAiChat,
                UpstreamWire.CopilotChat);

            await GenerativePipelineRunner.ExecuteAsync(
                context,
                decision,
                _access,
                buffer.AsMemory(0, length),
                context.RequestAborted);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            if (context.Response.HasStarted)
            {
                context.Abort();
                return;
            }

            await ChatCompletionsErrorEncoder.WriteAsync(context, ProxyError.Internal(ex.Message));
        }
        finally
        {
            if (buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }
}
