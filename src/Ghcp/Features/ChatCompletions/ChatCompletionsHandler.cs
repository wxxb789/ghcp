using System.Buffers;
using System.IO.Pipelines;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.ChatCompletions;

public sealed class ChatCompletionsHandler
{
    private const int InitialBufferSize = 16 * 1024;

    private readonly GenerativePipelineRunner _runner;

    public ChatCompletionsHandler(GenerativePipelineRunner runner)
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
                ClientProtocol.OpenAiChat,
                buffer.AsMemory(0, length),
                context.RequestAborted);
        }
        catch (ProxyErrorException ex)
        {
            await WriteFailureAsync(context, ex.Error);
        }
        catch (BadHttpRequestException ex)
        {
            await WriteFailureAsync(context, ProxyError.InvalidRequest(ex.StatusCode, ex.Message));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            await WriteFailureAsync(context, ProxyError.Internal(ex.Message));
        }
        finally
        {
            if (buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }
    }

    private static async Task WriteFailureAsync(HttpContext context, ProxyError error)
    {
        if (context.Response.HasStarted)
        {
            context.Abort();
            return;
        }

        await ChatCompletionsErrorEncoder.WriteAsync(context, error);
    }
}
